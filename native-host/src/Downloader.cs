using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace JableDownload.NativeHost
{
    internal sealed class DownloadTaskLease : IDisposable
    {
        internal const int MaximumConcurrentDownloads = 10;

        private readonly FileStream lockStream;
        private readonly string lockPath;

        private DownloadTaskLease(FileStream lockStream, string lockPath)
        {
            this.lockStream = lockStream;
            this.lockPath = lockPath;
        }

        public static DownloadTaskLease Acquire()
        {
            string stateDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "JableDownload");
            return AcquireAt(stateDirectory);
        }

        internal static DownloadTaskLease AcquireAt(string stateDirectory)
        {
            if (string.IsNullOrWhiteSpace(stateDirectory))
            {
                throw new ArgumentException("The task lock directory is invalid.", "stateDirectory");
            }

            Directory.CreateDirectory(stateDirectory);
            string normalizedDirectory = Path.GetFullPath(stateDirectory);
            for (int slot = 1; slot <= MaximumConcurrentDownloads; slot++)
            {
                string lockPath = Path.Combine(
                    normalizedDirectory,
                    "download-" + slot.ToString(CultureInfo.InvariantCulture) + ".lock");
                try
                {
                    FileStream stream = new FileStream(
                        lockPath,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        1,
                        FileOptions.None);
                    return new DownloadTaskLease(stream, lockPath);
                }
                catch (IOException)
                {
                }
            }

            throw new ValidationException("BUSY", "The maximum number of Jable download tasks is active.");
        }

        public void Dispose()
        {
            lockStream.Dispose();
            try
            {
                File.Delete(lockPath);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    internal sealed class DownloadRunner
    {
        private const int MaximumTaskMilliseconds = 6 * 60 * 60 * 1000;
        private const int ProcessExitWaitMilliseconds = 10000;
        private const int StreamPumpJoinMilliseconds = 5000;
        private const string DownloadThreadCount = "4";
        private const string DownloadRetryCount = "2";
        private const string HttpRequestTimeoutSeconds = "30";

        private readonly HostConfiguration configuration;
        private readonly NativeMessageWriter writer;
        private readonly CountdownEvent activeTasks;

        public DownloadRunner(HostConfiguration configuration, NativeMessageWriter writer, CountdownEvent activeTasks)
        {
            this.configuration = configuration;
            this.writer = writer;
            this.activeTasks = activeTasks;
        }

        public void Start(DownloadRequest request)
        {
            DownloadTaskLease taskLease = null;
            RestrictedConnectProxy proxy = null;
            Process process = null;
            Thread outputPump = null;
            Thread errorPump = null;
            DownloadProgressEmitter progressEmitter = null;
            string tempRoot = null;
            bool processStarted = false;
            bool taskCountAdded = false;
            bool ownershipTransferred = false;

            try
            {
                taskLease = DownloadTaskLease.Acquire();

                string taskId = Guid.NewGuid().ToString("N");
                string saveName = FileNameSanitizer.NormalizeTitle(request.Title) + "-" + taskId.Substring(0, 8);
                tempRoot = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "JableDownload",
                    "tmp",
                    taskId);
                Directory.CreateDirectory(tempRoot);

                proxy = new RestrictedConnectProxy();
                string[] arguments = BuildArguments(
                    request,
                    tempRoot,
                    saveName,
                    configuration.FfmpegPath,
                    proxy.ProxyUrl);

                process = CreateProcess(configuration.DownloaderPath, arguments);
                activeTasks.AddCount();
                taskCountAdded = true;

                if (!process.Start())
                {
                    throw new InvalidOperationException("The downloader process did not start.");
                }
                processStarted = true;
                process.StandardInput.Close();

                if (!TryWrite(NativeResponse.Accepted(request.RequestId, taskId)))
                {
                    throw new IOException("The native messaging port closed before task acceptance.");
                }

                if (request.Kind == "download-progress")
                {
                    progressEmitter = new DownloadProgressEmitter(delegate(DownloadProgress progress)
                    {
                        TryWrite(NativeResponse.Progress(
                            request.RequestId,
                            taskId,
                            progress.Phase,
                            progress.Percent));
                    });
                    TryWrite(NativeResponse.Progress(request.RequestId, taskId, "preparing", 0));
                }
                outputPump = StartStreamPump(process.StandardOutput, progressEmitter, "stdout");
                errorPump = StartStreamPump(process.StandardError, null, "stderr");

                Process capturedProcess = process;
                RestrictedConnectProxy capturedProxy = proxy;
                DownloadTaskLease capturedLease = taskLease;
                Thread capturedOutputPump = outputPump;
                Thread capturedErrorPump = errorPump;
                DownloadProgressEmitter capturedProgressEmitter = progressEmitter;
                string capturedTempRoot = tempRoot;
                bool queued = ThreadPool.QueueUserWorkItem(delegate
                {
                    WaitForCompletion(
                        capturedProcess,
                        capturedProxy,
                        capturedLease,
                        capturedTempRoot,
                        request.RequestId,
                        taskId,
                        capturedOutputPump,
                        capturedErrorPump,
                        capturedProgressEmitter);
                });
                if (!queued)
                {
                    throw new InvalidOperationException("The downloader completion worker could not be queued.");
                }
                ownershipTransferred = true;
            }
            finally
            {
                if (!ownershipTransferred)
                {
                    if (processStarted)
                    {
                        TerminateAndReap(process);
                    }
                    FinishStreamPumps(outputPump, errorPump, progressEmitter);
                    DisposeProcess(process);
                    DisposeProxy(proxy);
                    DisposeLease(taskLease);
                    TryDeleteEmptyDirectory(tempRoot);
                    if (taskCountAdded)
                    {
                        activeTasks.Signal();
                    }
                }
            }
        }

        internal static string[] BuildArguments(
            DownloadRequest request,
            string tempRoot,
            string saveName,
            string ffmpegPath,
            string proxyUrl)
        {
            return new string[]
            {
                request.MediaUrl,
                "--save-dir", request.DownloadRoot,
                "--tmp-dir", tempRoot,
                "--save-name", saveName,
                "--thread-count", DownloadThreadCount,
                "--download-retry-count", DownloadRetryCount,
                "--http-request-timeout", HttpRequestTimeoutSeconds,
                "--use-system-proxy", "false",
                "--custom-proxy", proxyUrl,
                "--auto-select",
                "--no-date-info",
                "--no-ansi-color",
                "--no-log",
                "--disable-update-check",
                "--ui-language", "en-US",
                "--ffmpeg-binary-path", ffmpegPath,
                "-M", "format=mp4:muxer=ffmpeg:keep=false",
            };
        }

        private static Process CreateProcess(string downloaderPath, IEnumerable<string> arguments)
        {
            Process process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = downloaderPath,
                Arguments = WindowsCommandLine.Join(arguments),
                WorkingDirectory = Path.GetDirectoryName(downloaderPath),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            return process;
        }

        private static Thread StartStreamPump(
            StreamReader reader,
            DownloadProgressEmitter progressEmitter,
            string streamName)
        {
            Thread thread = new Thread(new ThreadStart(delegate
            {
                char[] characters = new char[2048];
                try
                {
                    while (true)
                    {
                        int read = reader.Read(characters, 0, characters.Length);
                        if (read <= 0)
                        {
                            return;
                        }
                        if (progressEmitter != null)
                        {
                            progressEmitter.Feed(new string(characters, 0, read));
                        }
                    }
                }
                catch (IOException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
            }));
            thread.IsBackground = true;
            thread.Name = "JableDownload downloader " + streamName + " pump";
            thread.Start();
            return thread;
        }

        private void WaitForCompletion(
            Process process,
            RestrictedConnectProxy proxy,
            DownloadTaskLease taskLease,
            string tempRoot,
            string requestId,
            string taskId,
            Thread outputPump,
            Thread errorPump,
            DownloadProgressEmitter progressEmitter)
        {
            IDictionary<string, object> terminalResponse;
            try
            {
                bool exited = process.WaitForExit(MaximumTaskMilliseconds);
                if (!exited)
                {
                    TerminateAndReap(process);
                    terminalResponse = NativeResponse.Failed(
                        requestId,
                        taskId,
                        "DOWNLOAD_TIMEOUT",
                        "The download exceeded the six-hour task limit.");
                }
                else
                {
                    process.WaitForExit();
                    int exitCode = process.ExitCode;
                    terminalResponse = exitCode == 0
                        ? NativeResponse.Completed(requestId, taskId, exitCode)
                        : NativeResponse.Failed(
                            requestId,
                            taskId,
                            "DOWNLOADER_FAILED",
                            "The downloader did not complete the task.");
                }
            }
            catch
            {
                TerminateAndReap(process);
                terminalResponse = NativeResponse.Failed(
                    requestId,
                    taskId,
                    "DOWNLOADER_FAILED",
                    "The downloader process terminated unexpectedly.");
            }
            finally
            {
                FinishStreamPumps(outputPump, errorPump, progressEmitter);
                DisposeProcess(process);
                DisposeProxy(proxy);
                DisposeLease(taskLease);
                TryDeleteEmptyDirectory(tempRoot);
            }
            try
            {
                TryWrite(terminalResponse);
            }
            finally
            {
                activeTasks.Signal();
            }
        }

        private static void FinishStreamPumps(
            Thread outputPump,
            Thread errorPump,
            DownloadProgressEmitter progressEmitter)
        {
            JoinStreamPump(outputPump);
            JoinStreamPump(errorPump);
            if (progressEmitter != null)
            {
                progressEmitter.Stop();
            }
        }

        private static void JoinStreamPump(Thread thread)
        {
            if (thread != null && thread != Thread.CurrentThread)
            {
                thread.Join(StreamPumpJoinMilliseconds);
            }
        }

        private static void TerminateAndReap(Process process)
        {
            if (process == null)
            {
                return;
            }
            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }

            try
            {
                process.WaitForExit(ProcessExitWaitMilliseconds);
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }

        private bool TryWrite(IDictionary<string, object> response)
        {
            try
            {
                writer.Write(response);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }

        private static void DisposeProcess(Process process)
        {
            if (process != null)
            {
                process.Dispose();
            }
        }

        private static void DisposeProxy(RestrictedConnectProxy proxy)
        {
            if (proxy != null)
            {
                proxy.Dispose();
            }
        }

        private static void DisposeLease(DownloadTaskLease taskLease)
        {
            if (taskLease != null)
            {
                taskLease.Dispose();
            }
        }

        internal static void TryDeleteEmptyDirectory(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }
            try
            {
                Directory.Delete(path, false);
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
