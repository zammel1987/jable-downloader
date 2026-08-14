using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;

namespace JableDownload.NativeHost
{
    internal static class SelfTests
    {
        private static int assertions;

        public static int Run()
        {
            string temporaryDirectory = null;
            try
            {
                AssertEqual("\"simple\"", WindowsCommandLine.QuoteArgument("simple"));
                AssertEqual("\"a b\"", WindowsCommandLine.QuoteArgument("a b"));
                AssertEqual("\"a\\\"b\"", WindowsCommandLine.QuoteArgument("a\"b"));
                AssertEqual("\"C:\\path\\\\\"", WindowsCommandLine.QuoteArgument("C:\\path\\"));

                AssertEqual(false, RequestValidator.IsPublicAddress(IPAddress.Parse("127.0.0.1")));
                AssertEqual(false, RequestValidator.IsPublicAddress(IPAddress.Parse("192.168.1.1")));
                AssertEqual(false, RequestValidator.IsPublicAddress(IPAddress.Parse("::1")));
                AssertEqual(false, RequestValidator.IsPublicAddress(IPAddress.Parse("192.0.2.1")));
                AssertEqual(false, RequestValidator.IsPublicAddress(IPAddress.Parse("198.51.100.1")));
                AssertEqual(false, RequestValidator.IsPublicAddress(IPAddress.Parse("203.0.113.1")));
                AssertEqual(false, RequestValidator.IsPublicAddress(IPAddress.Parse("::ffff:127.0.0.1")));
                AssertEqual(false, RequestValidator.IsPublicAddress(IPAddress.Parse("::ffff:10.0.0.1")));
                AssertEqual(false, RequestValidator.IsPublicAddress(IPAddress.Parse("64:ff9b::c0a8:101")));
                AssertEqual(false, RequestValidator.IsPublicAddress(IPAddress.Parse("2001:db8::1")));
                AssertEqual(false, RequestValidator.IsPublicAddress(IPAddress.Parse("2002:c0a8:101::")));
                AssertEqual(false, RequestValidator.IsPublicAddress(IPAddress.Parse("3ffe::1")));
                AssertEqual(false, RequestValidator.IsPublicAddress(IPAddress.Parse("3fff::1")));
                AssertEqual(true, RequestValidator.IsPublicAddress(IPAddress.Parse("1.1.1.1")));
                AssertEqual(true, RequestValidator.IsPublicAddress(IPAddress.Parse("2001:4860:4860::8888")));
                AssertEqual(true, RequestValidator.IsPublicAddress(IPAddress.Parse("::ffff:1.1.1.1")));
                AssertThrows<ValidationException>(delegate { RequestValidator.ValidateMediaUrl("http://cdn.example/a.m3u8"); });
                AssertThrows<ValidationException>(delegate { RequestValidator.ValidateMediaUrl("https://cdn.example:8443/a.m3u8"); });
                AssertThrows<ValidationException>(delegate { RequestValidator.ValidateMediaUrl("https://127.0.0.1/a.m3u8"); });
                RequestValidator.ValidateMediaUrl("https://cdn.example/a.m3u8");
                RequestValidator.ValidatePageUrl("https://jable.tv/videos/demo/");
                AssertThrows<ValidationException>(delegate { RequestValidator.ValidatePageUrl("https://evil.example/videos/demo/"); });

                AssertEqual("jable-video", FileNameSanitizer.NormalizeTitle("CON"));
                AssertEqual("jable-video", FileNameSanitizer.NormalizeTitle("CONIN$"));
                AssertEqual("jable-video", FileNameSanitizer.NormalizeTitle("COM¹.txt"));
                AssertEqual("_evil_", FileNameSanitizer.NormalizeTitle("../evil?"));

                temporaryDirectory = Path.Combine(Path.GetTempPath(), "jable-host-self-test-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(temporaryDirectory);
                AssertEqual(Path.GetFullPath(temporaryDirectory), PathPolicy.NormalizeDownloadRoot(temporaryDirectory));
                AssertThrows<ValidationException>(delegate { PathPolicy.NormalizeDownloadRoot(Path.GetPathRoot(temporaryDirectory)); });
                VerifyDefaultDownloadRoot(temporaryDirectory);
                VerifyDownloadTaskLease(temporaryDirectory);
                VerifyDownloadArguments(temporaryDirectory);
                VerifyProgressRequest(temporaryDirectory);

                VerifyNativeFrame("测试-🎬");
                VerifyConnectProxyPolicy();
                VerifyRequestParser();
                VerifyProgressParser();
                VerifyCompletionReleasesLeaseBeforeNotification(temporaryDirectory);
                VerifyProgressResponse();

                Console.WriteLine("Native host self-tests passed: " + assertions);
                return 0;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine("Native host self-test failed: " + exception.Message);
                return 1;
            }
            finally
            {
                if (!string.IsNullOrEmpty(temporaryDirectory) && Directory.Exists(temporaryDirectory))
                {
                    Directory.Delete(temporaryDirectory, false);
                }
            }
        }

        private static void VerifyNativeFrame(string value)
        {
            byte[] payload = new UTF8Encoding(false).GetBytes(value);
            using (MemoryStream stream = new MemoryStream())
            {
                stream.WriteByte((byte)(payload.Length & 0xff));
                stream.WriteByte((byte)((payload.Length >> 8) & 0xff));
                stream.WriteByte((byte)((payload.Length >> 16) & 0xff));
                stream.WriteByte((byte)((payload.Length >> 24) & 0xff));
                stream.Write(payload, 0, payload.Length);
                stream.Position = 0;
                AssertEqual(value, NativeMessageReader.Read(stream));
            }
        }

        private static void VerifyRequestParser()
        {
            string json = "{\"protocolVersion\":1,\"requestId\":\"12345678-1234-1234-1234-123456789abc\",\"kind\":\"download\",\"mediaUrl\":\"https://cdn.example/a.m3u8\",\"title\":\"Demo\",\"pageUrl\":\"https://jable.tv/videos/demo/\",\"downloadRoot\":\"D:\\\\Downloads\\\\Jable\"}";
            DownloadRequest request = DownloadRequestParser.Parse(json);
            AssertEqual(1, request.ProtocolVersion);
            AssertEqual("download", request.Kind);
            AssertThrows<ValidationException>(delegate
            {
                DownloadRequestParser.Parse(json.Substring(0, json.Length - 1) + ",\"command\":\"cmd.exe\"}");
            });
            AssertThrows<ValidationException>(delegate
            {
                DownloadRequestParser.Parse(json.Substring(0, json.Length - 1) + ",\"kind\":\"command\"}");
            });

            StringBuilder deepJson = new StringBuilder("{\"requestId\":");
            for (int depth = 0; depth < 20; depth += 1)
            {
                deepJson.Append("{\"nested\":");
            }
            deepJson.Append("\"value\"");
            deepJson.Append('}', 21);
            AssertEqual(
                "00000000-0000-0000-0000-000000000000",
                Program.TryReadRequestId(deepJson.ToString()));
        }

        private static void VerifyProgressParser()
        {
            DownloaderProgressParser parser = new DownloaderProgressParser();
            DownloadProgress progress;

            AssertEqual(false, parser.TryRead("Loading https://cdn.example/a.m3u8?discount=50%", out progress));

            parser = new DownloaderProgressParser();
            AssertEqual(false, parser.TryRead(
                "WARN : fMP4 is detected, binary merging is automatically enabled\r\n", out progress));
            AssertEqual(false, parser.TryRead(
                "Vid 1920x1080 0/100 0.00%"
                + "Aud English | en 0/100 0.00%", out progress));
            AssertEqual(true, parser.TryRead(
                "Vid 1920x1080 42/100 42.00%"
                + "Aud English | en 42/100 42.00%", out progress));
            AssertEqual("downloading", progress.Phase);
            AssertEqual(42, progress.Percent);
            AssertEqual(false, parser.TryRead("Binary merging...", out progress));
            AssertEqual(true, parser.TryRead(
                "Vid 1920x1080 50/100 50.00%"
                + "Aud English | en 50/100 50.00%", out progress));
            AssertEqual("downloading", progress.Phase);
            AssertEqual(50, progress.Percent);
            AssertEqual(false, parser.TryRead("ffmpeg merging...", out progress));
            AssertEqual(true, parser.TryRead(
                "Vid 1920x1080 60/100 60.00%"
                + "Aud English | en 60/100 60.00%", out progress));
            AssertEqual("downloading", progress.Phase);
            AssertEqual(60, progress.Percent);
            AssertEqual(false, parser.TryRead("Start merging track segments", out progress));
            AssertEqual(true, parser.TryRead(
                "Vid 1920x1080 70/100 70.00%"
                + "Aud English | en 70/100 70.00%", out progress));
            AssertEqual("downloading", progress.Phase);
            AssertEqual(70, progress.Percent);

            parser = new DownloaderProgressParser();
            AssertEqual(false, parser.TryRead(
                "Vid 1920x1080 80/100 80.00% 8.00MB/10.00MB", out progress));
            AssertEqual(true, parser.TryRead(
                "Aud English | en 0/100 0.00% - - --:--:--"
                + "Vid 1920x1080 90/100 90.00% 9.00MB/10.00MB"
                + "Aud English | en 10/100 10.00% 1.00MB/10.00MB", out progress));
            AssertEqual(50, progress.Percent);

            parser = new DownloaderProgressParser();
            AssertEqual(false, parser.TryRead(
                "Vid 1920x1080 0/100 0.00%"
                + "Aud English | en 0/100 0.00%"
                + "Aud Japanese | ja 0/100 0.00%", out progress));
            AssertEqual(true, parser.TryRead(
                "Vid 1920x1080 100/100 100.00%"
                + "Aud English | en 100/100 100.00%"
                + "Aud Japanese | ja 0/100 0.00%", out progress));
            AssertEqual(66, progress.Percent);

            string splitInvariantStream =
                "Vid 1920x1080 0/100 0.00%"
                + "Aud English | en 0/100 0.00%"
                + "Aud Japanese | ja 0/100 0.00%"
                + "Vid 1920x1080 100/100 100.00%"
                + "Aud English | en 100/100 100.00%"
                + "Aud Japanese | ja 0/100 0.00%";
            for (int split = 1; split < splitInvariantStream.Length; split += 1)
            {
                parser = new DownloaderProgressParser();
                DownloadProgress observed = null;
                DownloadProgress candidate;
                if (parser.TryRead(splitInvariantStream.Substring(0, split), out candidate))
                {
                    observed = candidate;
                }
                if (parser.TryRead(splitInvariantStream.Substring(split), out candidate))
                {
                    observed = candidate;
                }
                AssertEqual(true, observed != null);
                AssertEqual(66, observed.Percent);
            }

            parser = new DownloaderProgressParser();
            DownloadProgress characterObserved = null;
            for (int index = 0; index < splitInvariantStream.Length; index += 1)
            {
                DownloadProgress candidate;
                if (parser.TryRead(splitInvariantStream[index].ToString(), out candidate))
                {
                    characterObserved = candidate;
                }
            }
            AssertEqual(true, characterObserved != null);
            AssertEqual(66, characterObserved.Percent);

            parser = new DownloaderProgressParser();
            AssertEqual(false, parser.TryRead(
                "Vid 1920x1080 0/100 0.00%"
                + "Sub English 0/100 0.00%"
                + "Sub English 0/100 0.00%", out progress));
            AssertEqual(true, parser.TryRead(
                "Vid 1920x1080 100/100 100.00%"
                + "Sub English 100/100 100.00%"
                + "Sub English 0/100 0.00%", out progress));
            AssertEqual(66, progress.Percent);

            parser = new DownloaderProgressParser();
            AssertEqual(false, parser.TryRead("Vid 1920x1080 4", out progress));
            AssertEqual(false, parser.TryRead("2/100 42.00% 4.20MB/10.00MB 1.00MBps", out progress));
            AssertEqual(true, parser.TryRead("Vid 1920x1080 43/100 43.00%", out progress));
            AssertEqual("downloading", progress.Phase);
            AssertEqual(43, progress.Percent);

            parser = new DownloaderProgressParser();
            AssertEqual(false, parser.TryRead(
                "Vid 1920x1080 0/100 0.00% - - --:--:--"
                + "Aud English 0/100 0.00% - - --:--:--", out progress));
            AssertEqual(true, parser.TryRead(
                "Vid 1920x1080 100/100 100.00% 5.00MB - 00:00:00"
                + "Aud English 0/100 0.00% - - --:--:--", out progress));
            AssertEqual(50, progress.Percent);
            AssertEqual(true, parser.TryRead(
                "Vid 1920x1080 100/100 100.00% 5.00MB - 00:00:00"
                + "Aud English 100/100 100.00% 1.00MB - 00:00:00", out progress));
            AssertEqual(99, progress.Percent);
            AssertEqual(false, parser.TryRead("Vid 1920x1080 10/100 80.00%", out progress));
            AssertEqual(true, parser.TryRead("Muxing to output.mp4", out progress));
            AssertEqual("merging", progress.Phase);
            AssertEqual(99, progress.Percent);
            parser.TryRead(new string('x', 5000), out progress);
            AssertEqual(false, parser.TryRead("Vid 1920x1080 100/100 100.00%", out progress));

            parser.TryRead(new string('x', 12000), out progress);
            AssertEqual(true, parser.BufferedCharacterCount <= 4096);
        }

        private static void VerifyProgressRequest(string directory)
        {
            DownloadRequest request = new DownloadRequest
            {
                ProtocolVersion = 1,
                RequestId = "12345678-1234-1234-1234-123456789abc",
                Kind = "download-progress",
                MediaUrl = "https://cdn.example/video.m3u8",
                Title = "Demo",
                PageUrl = "https://jable.tv/videos/demo/",
                DownloadRoot = directory,
            };
            RequestValidator.Validate(request);
            AssertEqual("download-progress", request.Kind);
            request.RequestId = "----------------";
            AssertThrows<ValidationException>(delegate { RequestValidator.Validate(request); });
            request.RequestId = "12345678-1234-1234-1234-123456789abc";
            request.Kind = "command";
            AssertThrows<ValidationException>(delegate { RequestValidator.Validate(request); });
        }

        private static void VerifyProgressResponse()
        {
            System.Collections.Generic.IDictionary<string, object> response = NativeResponse.Progress(
                "12345678-1234-1234-1234-123456789abc",
                "task-id",
                "downloading",
                42);
            AssertEqual("progress", response["kind"]);
            AssertEqual(true, response["ok"]);
            AssertEqual("downloading", response["phase"]);
            AssertEqual(42, response["percent"]);
            AssertEqual(false, response.ContainsKey("message"));
        }

        private static void VerifyConnectProxyPolicy()
        {
            using (RestrictedConnectProxy proxy = new RestrictedConnectProxy())
            {
                AssertEqual(IPAddress.Loopback, proxy.ListenAddress);
                AssertEqual(true, proxy.ProxyUrl.StartsWith("http://127.0.0.1:", StringComparison.Ordinal));
            }
            AssertEqual(
                "cdn.example",
                ConnectRequestPolicy.ParseHeader(Encoding.ASCII.GetBytes(
                    "CONNECT cdn.example:443 HTTP/1.1\r\nHost: cdn.example:443\r\n\r\n")));
            AssertThrows<IOException>(delegate
            {
                ConnectRequestPolicy.ParseHeader(Encoding.ASCII.GetBytes(
                    "GET https://cdn.example/a.m3u8 HTTP/1.1\r\nHost: cdn.example\r\n\r\n"));
            });
            AssertThrows<IOException>(delegate
            {
                ConnectRequestPolicy.ParseHeader(Encoding.ASCII.GetBytes(
                    "CONNECT cdn.example:80 HTTP/1.1\r\nHost: cdn.example:80\r\n\r\n"));
            });
            AssertThrows<IOException>(delegate
            {
                ConnectRequestPolicy.ParseHeader(Encoding.ASCII.GetBytes(
                    "CONNECT 127.0.0.1:443 HTTP/1.1\r\nHost: 127.0.0.1:443\r\n\r\n"));
            });
            AssertThrows<IOException>(delegate
            {
                ConnectRequestPolicy.ParseHeader(Encoding.ASCII.GetBytes(
                    "CONNECT cdn.example:443 HTTP/1.1\r\nHost: other.example:443\r\n\r\n"));
            });
            AssertThrows<IOException>(delegate
            {
                ConnectRequestPolicy.ParseHeader(Encoding.ASCII.GetBytes(
                    "CONNECT cdn.example:443 HTTP/1.1\r\nHost: cdn.example:443\r\nContent-Length: 1\r\n\r\n"));
            });
        }

        private static void VerifyDownloadTaskLease(string directory)
        {
            DownloadTaskLease[] leases = new DownloadTaskLease[DownloadTaskLease.MaximumConcurrentDownloads];
            try
            {
                for (int index = 0; index < leases.Length; index++)
                {
                    leases[index] = DownloadTaskLease.AcquireAt(directory);
                }
                AssertEqual(DownloadTaskLease.MaximumConcurrentDownloads, leases.Length);
                AssertThrows<ValidationException>(delegate
                {
                    using (DownloadTaskLease duplicate = DownloadTaskLease.AcquireAt(directory))
                    {
                    }
                });

                leases[0].Dispose();
                leases[0] = null;
                using (DownloadTaskLease reacquired = DownloadTaskLease.AcquireAt(directory))
                {
                    AssertEqual(true, reacquired != null);
                }
            }
            finally
            {
                for (int index = 0; index < leases.Length; index++)
                {
                    if (leases[index] != null)
                    {
                        leases[index].Dispose();
                    }
                }
            }
        }

        private static void VerifyDefaultDownloadRoot(string directory)
        {
            string defaultRoot = Path.Combine(directory, "default-download");
            try
            {
                string resolved = PathPolicy.ResolveDownloadRoot(
                    RequestValidator.DefaultDownloadRootToken,
                    defaultRoot);
                AssertEqual(Path.GetFullPath(defaultRoot), resolved);
                AssertEqual(true, Directory.Exists(defaultRoot));
            }
            finally
            {
                if (Directory.Exists(defaultRoot))
                {
                    Directory.Delete(defaultRoot, false);
                }
            }
        }

        private static void VerifyCompletionReleasesLeaseBeforeNotification(string directory)
        {
            using (CompletionProbeStream output = new CompletionProbeStream(directory))
            using (CountdownEvent activeTasks = new CountdownEvent(1))
            {
                NativeMessageWriter writer = new NativeMessageWriter(output);
                DownloadRunner runner = new DownloadRunner(null, writer, activeTasks);
                DownloadTaskLease lease = DownloadTaskLease.AcquireAt(directory);
                Process process = new Process();
                process.StartInfo = new ProcessStartInfo
                {
                    FileName = Environment.GetEnvironmentVariable("ComSpec"),
                    Arguments = "/d /c exit 0",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                if (!process.Start())
                {
                    throw new InvalidOperationException("The lifecycle probe process did not start.");
                }

                MethodInfo waitForCompletion = typeof(DownloadRunner).GetMethod(
                    "WaitForCompletion",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (waitForCompletion == null)
                {
                    throw new InvalidOperationException("The download completion worker was not found.");
                }
                waitForCompletion.Invoke(runner, new object[]
                {
                    process,
                    null,
                    lease,
                    null,
                    "12345678-1234-1234-1234-123456789abc",
                    "task-id",
                    null,
                    null,
                    null,
                });

                AssertEqual(true, output.LeaseAvailableAtNotification);
            }
        }

        private sealed class CompletionProbeStream : MemoryStream
        {
            private readonly string stateDirectory;
            private bool probed;

            public CompletionProbeStream(string stateDirectory)
            {
                this.stateDirectory = stateDirectory;
            }

            public bool LeaseAvailableAtNotification { get; private set; }

            public override void Flush()
            {
                base.Flush();
                if (probed)
                {
                    return;
                }
                probed = true;
                try
                {
                    using (DownloadTaskLease nextTask = DownloadTaskLease.AcquireAt(stateDirectory))
                    {
                        LeaseAvailableAtNotification = true;
                    }
                }
                catch (ValidationException)
                {
                    LeaseAvailableAtNotification = false;
                }
            }
        }

        private static void VerifyDownloadArguments(string directory)
        {
            DownloadRequest request = new DownloadRequest
            {
                MediaUrl = "https://cdn.example/video.m3u8",
                DownloadRoot = directory,
            };
            string proxyUrl = "http://127.0.0.1:54321";
            string[] arguments = DownloadRunner.BuildArguments(
                request,
                directory,
                "safe-name",
                Path.Combine(directory, "ffmpeg.exe"),
                proxyUrl);
            AssertEqual(request.MediaUrl, arguments[0]);
            AssertArgumentPair(arguments, "--thread-count", "4");
            AssertArgumentPair(arguments, "--download-retry-count", "2");
            AssertArgumentPair(arguments, "--http-request-timeout", "30");
            AssertArgumentPair(arguments, "--use-system-proxy", "false");
            AssertArgumentPair(arguments, "--custom-proxy", proxyUrl);
            AssertArgumentPair(arguments, "--ui-language", "en-US");
        }

        private static void AssertArgumentPair(string[] arguments, string name, string value)
        {
            assertions += 1;
            for (int index = 0; index + 1 < arguments.Length; index += 1)
            {
                if (arguments[index] == name && arguments[index + 1] == value)
                {
                    return;
                }
            }
            throw new InvalidOperationException("Required downloader argument is missing: " + name);
        }


        private static void AssertEqual<T>(T expected, T actual)
        {
            assertions += 1;
            if (!object.Equals(expected, actual))
            {
                throw new InvalidOperationException("Expected '" + expected + "' but received '" + actual + "'.");
            }
        }

        private static void AssertThrows<T>(Action action) where T : Exception
        {
            assertions += 1;
            try
            {
                action();
            }
            catch (T)
            {
                return;
            }
            throw new InvalidOperationException("Expected exception " + typeof(T).Name + ".");
        }
    }
}
