using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace JableDownload.NativeHost
{
    internal sealed class HostConfiguration
    {
        public string AllowedOrigin { get; private set; }
        public string DownloaderSha256 { get; private set; }
        public string FfmpegSha256 { get; private set; }
        public string BaseDirectory { get; private set; }

        public string DownloaderPath
        {
            get { return Path.Combine(BaseDirectory, "vendor", "N_m3u8DL-RE.exe"); }
        }

        public string FfmpegPath
        {
            get { return Path.Combine(BaseDirectory, "vendor", "ffmpeg.exe"); }
        }

        public static HostConfiguration Load(string baseDirectory)
        {
            string path = Path.Combine(baseDirectory, "native-host-config.json");
            if (!File.Exists(path))
            {
                throw new InvalidDataException("Native host configuration is missing.");
            }

            string json = File.ReadAllText(path);
            FlatJsonGuard.Validate(json, new string[]
            {
                "allowedOrigin", "downloaderSha256", "ffmpegSha256",
            });
            JavaScriptSerializer serializer = CreateSerializer();
            object parsed = serializer.DeserializeObject(json);
            IDictionary<string, object> values = parsed as IDictionary<string, object>;
            if (values == null || values.Count != 3
                || !values.ContainsKey("allowedOrigin")
                || !values.ContainsKey("downloaderSha256")
                || !values.ContainsKey("ffmpegSha256"))
            {
                throw new InvalidDataException("Native host configuration has an invalid schema.");
            }

            string allowedOrigin = RequireString(values, "allowedOrigin");
            string downloaderHash = RequireString(values, "downloaderSha256").ToUpperInvariant();
            string ffmpegHash = RequireString(values, "ffmpegSha256").ToUpperInvariant();
            if (!Regex.IsMatch(allowedOrigin, "^chrome-extension://[a-p]{32}/$", RegexOptions.CultureInvariant)
                || !Regex.IsMatch(downloaderHash, "^[A-F0-9]{64}$", RegexOptions.CultureInvariant)
                || !Regex.IsMatch(ffmpegHash, "^[A-F0-9]{64}$", RegexOptions.CultureInvariant))
            {
                throw new InvalidDataException("Native host configuration contains invalid values.");
            }

            return new HostConfiguration
            {
                AllowedOrigin = allowedOrigin,
                DownloaderSha256 = downloaderHash,
                FfmpegSha256 = ffmpegHash,
                BaseDirectory = Path.GetFullPath(baseDirectory),
            };
        }

        internal static JavaScriptSerializer CreateSerializer()
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = NativeMessageReader.MaximumRequestBytes;
            serializer.RecursionLimit = 12;
            return serializer;
        }

        internal static string RequireString(IDictionary<string, object> values, string key)
        {
            object value;
            if (!values.TryGetValue(key, out value) || !(value is string) || string.IsNullOrWhiteSpace((string)value))
            {
                throw new InvalidDataException("Required string field is missing.");
            }
            return (string)value;
        }
    }

    internal sealed class DownloadRequest
    {
        public int ProtocolVersion { get; set; }
        public string RequestId { get; set; }
        public string Kind { get; set; }
        public string MediaUrl { get; set; }
        public string Title { get; set; }
        public string PageUrl { get; set; }
        public string DownloadRoot { get; set; }
    }

    internal static class DownloadRequestParser
    {
        public static DownloadRequest Parse(string json)
        {
            string[] expected = new string[]
            {
                "protocolVersion", "requestId", "kind", "mediaUrl", "title", "pageUrl", "downloadRoot",
            };
            try
            {
                FlatJsonGuard.Validate(json, expected);
            }
            catch (InvalidDataException)
            {
                throw new ValidationException("INVALID_REQUEST", "The request schema is invalid.");
            }
            object parsed = HostConfiguration.CreateSerializer().DeserializeObject(json);
            IDictionary<string, object> values = parsed as IDictionary<string, object>;
            if (values == null || values.Count != 7)
            {
                throw new ValidationException("INVALID_REQUEST", "The request schema is invalid.");
            }

            foreach (string key in expected)
            {
                if (!values.ContainsKey(key))
                {
                    throw new ValidationException("INVALID_REQUEST", "The request schema is invalid.");
                }
            }

            object version;
            if (!values.TryGetValue("protocolVersion", out version) || !(version is int))
            {
                throw new ValidationException("INVALID_REQUEST", "The protocol version is invalid.");
            }

            return new DownloadRequest
            {
                ProtocolVersion = (int)version,
                RequestId = RequireRequestString(values, "requestId"),
                Kind = RequireRequestString(values, "kind"),
                MediaUrl = RequireRequestString(values, "mediaUrl"),
                Title = RequireRequestString(values, "title"),
                PageUrl = RequireRequestString(values, "pageUrl"),
                DownloadRoot = RequireRequestString(values, "downloadRoot"),
            };
        }

        private static string RequireRequestString(IDictionary<string, object> values, string key)
        {
            try
            {
                return HostConfiguration.RequireString(values, key);
            }
            catch (InvalidDataException)
            {
                throw new ValidationException("INVALID_REQUEST", "A required string field is invalid.");
            }
        }
    }

    internal static class FlatJsonGuard
    {
        private static readonly Regex PrimitivePattern = new Regex(
            "^(?:-?(?:0|[1-9][0-9]*)(?:\\.[0-9]+)?(?:[eE][+-]?[0-9]+)?|true|false|null)$",
            RegexOptions.CultureInvariant);

        public static void Validate(string json, IEnumerable<string> expectedProperties)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > NativeMessageReader.MaximumRequestBytes)
            {
                throw new InvalidDataException("JSON input is empty or too large.");
            }

            HashSet<string> expected = new HashSet<string>(expectedProperties, StringComparer.Ordinal);
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            int index = 0;
            SkipWhitespace(json, ref index);
            Expect(json, ref index, '{');
            bool first = true;

            while (true)
            {
                SkipWhitespace(json, ref index);
                if (index < json.Length && json[index] == '}')
                {
                    index += 1;
                    break;
                }

                if (!first)
                {
                    Expect(json, ref index, ',');
                    SkipWhitespace(json, ref index);
                    if (index < json.Length && json[index] == '}')
                    {
                        throw new InvalidDataException("Trailing JSON commas are not accepted.");
                    }
                }

                string property = ReadString(json, ref index);
                if (!expected.Contains(property) || !seen.Add(property))
                {
                    throw new InvalidDataException("JSON contains an unknown or duplicate property.");
                }

                SkipWhitespace(json, ref index);
                Expect(json, ref index, ':');
                SkipWhitespace(json, ref index);
                SkipValue(json, ref index);
                first = false;
            }

            SkipWhitespace(json, ref index);
            if (index != json.Length || seen.Count != expected.Count)
            {
                throw new InvalidDataException("JSON does not match the required flat object schema.");
            }
        }

        private static string ReadString(string json, ref int index)
        {
            if (index >= json.Length || json[index] != '"')
            {
                throw new InvalidDataException("A JSON string was expected.");
            }

            int start = index;
            index += 1;
            while (index < json.Length)
            {
                char character = json[index++];
                if (character == '"')
                {
                    string token = json.Substring(start, index - start);
                    try
                    {
                        return HostConfiguration.CreateSerializer().Deserialize<string>(token);
                    }
                    catch (InvalidOperationException)
                    {
                        throw new InvalidDataException("A JSON string is malformed.");
                    }
                }
                if (character < 0x20)
                {
                    throw new InvalidDataException("JSON strings cannot contain raw control characters.");
                }
                if (character != '\\')
                {
                    continue;
                }

                if (index >= json.Length)
                {
                    throw new InvalidDataException("A JSON escape sequence is incomplete.");
                }
                char escaped = json[index++];
                if (escaped == 'u')
                {
                    if (index + 4 > json.Length)
                    {
                        throw new InvalidDataException("A JSON Unicode escape is incomplete.");
                    }
                    for (int offset = 0; offset < 4; offset += 1)
                    {
                        if (!Uri.IsHexDigit(json[index + offset]))
                        {
                            throw new InvalidDataException("A JSON Unicode escape is invalid.");
                        }
                    }
                    index += 4;
                }
                else if ("\"\\/bfnrt".IndexOf(escaped) < 0)
                {
                    throw new InvalidDataException("A JSON escape sequence is invalid.");
                }
            }
            throw new InvalidDataException("A JSON string is unterminated.");
        }

        private static void SkipValue(string json, ref int index)
        {
            if (index >= json.Length)
            {
                throw new InvalidDataException("A JSON value is missing.");
            }
            if (json[index] == '"')
            {
                ReadString(json, ref index);
                return;
            }
            if (json[index] == '{' || json[index] == '[')
            {
                throw new InvalidDataException("Nested JSON values are not accepted.");
            }

            int start = index;
            while (index < json.Length && json[index] != ',' && json[index] != '}')
            {
                index += 1;
            }
            string token = json.Substring(start, index - start).Trim();
            if (!PrimitivePattern.IsMatch(token))
            {
                throw new InvalidDataException("A JSON primitive value is invalid.");
            }
        }

        private static void SkipWhitespace(string json, ref int index)
        {
            while (index < json.Length && (json[index] == ' ' || json[index] == '\t' || json[index] == '\r' || json[index] == '\n'))
            {
                index += 1;
            }
        }

        private static void Expect(string json, ref int index, char expected)
        {
            if (index >= json.Length || json[index] != expected)
            {
                throw new InvalidDataException("JSON punctuation is invalid.");
            }
            index += 1;
        }
    }
    internal static class NativeResponse
    {
        public static IDictionary<string, object> Accepted(string requestId, string taskId)
        {
            return Base(requestId, "accepted", true, taskId);
        }

        public static IDictionary<string, object> Completed(string requestId, string taskId, int exitCode)
        {
            IDictionary<string, object> response = Base(requestId, "completed", true, taskId);
            response["exitCode"] = exitCode;
            return response;
        }

        public static IDictionary<string, object> Progress(
            string requestId,
            string taskId,
            string phase,
            int percent)
        {
            if ((phase != "preparing" && phase != "downloading" && phase != "merging")
                || percent < 0
                || percent > 99)
            {
                throw new ArgumentOutOfRangeException("percent", "Progress is outside the native contract.");
            }
            IDictionary<string, object> response = Base(requestId, "progress", true, taskId);
            response["phase"] = phase;
            response["percent"] = percent;
            return response;
        }

        public static IDictionary<string, object> Failed(string requestId, string taskId, string code, string message)
        {
            IDictionary<string, object> response = Base(requestId, "failed", false, taskId);
            response["error"] = new Dictionary<string, object>
            {
                { "code", code },
                { "message", message },
            };
            return response;
        }

        private static IDictionary<string, object> Base(string requestId, string kind, bool ok, string taskId)
        {
            Dictionary<string, object> response = new Dictionary<string, object>
            {
                { "protocolVersion", 1 },
                { "requestId", requestId },
                { "kind", kind },
                { "ok", ok },
            };
            if (!string.IsNullOrEmpty(taskId))
            {
                response["taskId"] = taskId;
            }
            return response;
        }
    }
}
