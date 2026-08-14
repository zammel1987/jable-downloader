using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace JableDownload.NativeHost
{
    internal static class Program
    {
        private const string UnknownRequestId = "00000000-0000-0000-0000-000000000000";
        private static readonly Regex ParentWindowPattern = new Regex(
            "^--parent-window=[0-9]+$",
            RegexOptions.CultureInvariant);

        private static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--self-test")
            {
                return SelfTests.Run();
            }

            try
            {
                string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
                HostConfiguration configuration = HostConfiguration.Load(baseDirectory);
                ValidateBrowserArguments(args, configuration.AllowedOrigin);
                HashVerifier.Verify(configuration.DownloaderPath, configuration.DownloaderSha256);
                HashVerifier.Verify(configuration.FfmpegPath, configuration.FfmpegSha256);

                using (Stream input = Console.OpenStandardInput())
                using (Stream output = Console.OpenStandardOutput())
                using (CountdownEvent activeTasks = new CountdownEvent(1))
                {
                    NativeMessageWriter writer = new NativeMessageWriter(output);
                    DownloadRunner runner = new DownloadRunner(configuration, writer, activeTasks);
                    try
                    {
                        ProcessMessages(input, writer, runner);
                    }
                    finally
                    {
                        activeTasks.Signal();
                        activeTasks.Wait();
                    }
                }
                return 0;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine("Native host stopped: " + exception.GetType().Name);
                return 1;
            }
        }

        private static void ProcessMessages(Stream input, NativeMessageWriter writer, DownloadRunner runner)
        {
            while (true)
            {
                string json = NativeMessageReader.Read(input);
                if (json == null)
                {
                    return;
                }

                string requestId = TryReadRequestId(json);
                try
                {
                    DownloadRequest request = DownloadRequestParser.Parse(json);
                    requestId = request.RequestId;
                    RequestValidator.Validate(request);
                    runner.Start(request);
                }
                catch (ValidationException exception)
                {
                    writer.Write(NativeResponse.Failed(requestId, null, exception.Code, "下载请求被安全策略拒绝。"));
                }
                catch (Exception exception)
                {
                    if (exception is InvalidOperationException
                        || exception is ArgumentException
                        || exception is IOException
                        || exception is UnauthorizedAccessException)
                    {
                        writer.Write(NativeResponse.Failed(requestId, null, "HOST_ERROR", "原生组件无法启动下载任务。"));
                        continue;
                    }
                    throw;
                }
            }
        }

        internal static string TryReadRequestId(string json)
        {
            try
            {
                object parsed = HostConfiguration.CreateSerializer().DeserializeObject(json);
                IDictionary<string, object> values = parsed as IDictionary<string, object>;
                object value;
                if (values != null && values.TryGetValue("requestId", out value) && value is string)
                {
                    string requestId = (string)value;
                    if (Regex.IsMatch(requestId, "^[a-f0-9-]{16,64}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    {
                        return requestId;
                    }
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (ArgumentException)
            {
            }
            return UnknownRequestId;
        }

        private static void ValidateBrowserArguments(string[] args, string allowedOrigin)
        {
            bool validCount = args.Length == 1 || args.Length == 2;
            bool validOrigin = args.Length >= 1 && args[0].Equals(allowedOrigin, StringComparison.Ordinal);
            bool validParentWindow = args.Length < 2 || ParentWindowPattern.IsMatch(args[1]);
            if (!validCount || !validOrigin || !validParentWindow)
            {
                throw new UnauthorizedAccessException("The native host caller is not allowed.");
            }
        }
    }
}
