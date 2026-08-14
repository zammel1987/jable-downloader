using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace JableDownload.NativeHost
{
    internal sealed class ValidationException : Exception
    {
        public string Code { get; private set; }

        public ValidationException(string code, string message)
            : base(message)
        {
            Code = code;
        }
    }

    internal static class RequestValidator
    {
        internal const string DefaultDownloadRootToken = "@default";

        private static readonly Regex RequestIdPattern = new Regex(
            "^(?:[a-f0-9]{32}|[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12})$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex VideoPathPattern = new Regex(
            "^/videos/[^/]+/?$",
            RegexOptions.CultureInvariant);

        public static void Validate(DownloadRequest request)
        {
            if (request.ProtocolVersion != 1
                || (request.Kind != "download" && request.Kind != "download-progress"))
            {
                throw new ValidationException("INVALID_REQUEST", "Unsupported native message operation.");
            }
            if (!RequestIdPattern.IsMatch(request.RequestId))
            {
                throw new ValidationException("INVALID_REQUEST", "The request id is invalid.");
            }

            Uri mediaUri = ValidateMediaUrl(request.MediaUrl);
            ValidatePageUrl(request.PageUrl);
            request.Title = FileNameSanitizer.NormalizeTitle(request.Title);
            request.DownloadRoot = PathPolicy.ResolveDownloadRoot(request.DownloadRoot, null);
            request.MediaUrl = mediaUri.AbsoluteUri;
        }

        internal static Uri ValidateMediaUrl(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 8192)
            {
                throw new ValidationException("INVALID_URL", "The media URL is empty or too long.");
            }

            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri)
                || uri.Scheme != Uri.UriSchemeHttps
                || !uri.IsDefaultPort
                || !string.IsNullOrEmpty(uri.UserInfo)
                || !string.IsNullOrEmpty(uri.Fragment)
                || Uri.CheckHostName(uri.DnsSafeHost) != UriHostNameType.Dns
                || uri.DnsSafeHost.IndexOf('.') < 1
                || uri.DnsSafeHost.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || uri.DnsSafeHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            {
                throw new ValidationException("INVALID_URL", "The media URL does not satisfy the security policy.");
            }
            return uri;
        }

        internal static void ValidatePageUrl(string value)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(value)
                || !Uri.TryCreate(value, UriKind.Absolute, out uri)
                || uri.Scheme != Uri.UriSchemeHttps
                || !uri.IsDefaultPort
                || !uri.Host.Equals("jable.tv", StringComparison.Ordinal)
                || !VideoPathPattern.IsMatch(uri.AbsolutePath))
            {
                throw new ValidationException("INVALID_PAGE", "The source page is not trusted.");
            }
        }

        internal static bool IsPublicAddress(IPAddress address)
        {
            if (address == null)
            {
                return false;
            }

            if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }
            if (IPAddress.IsLoopback(address))
            {
                return false;
            }

            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] bytes = address.GetAddressBytes();
                int first = bytes[0];
                int second = bytes[1];
                int third = bytes[2];
                bool specialDocumentationOrInfrastructure =
                    first == 192 && second == 0 && (third == 0 || third == 2)
                    || first == 192 && second == 31 && third == 196
                    || first == 192 && second == 52 && third == 193
                    || first == 192 && second == 88 && third == 99
                    || first == 192 && second == 175 && third == 48
                    || first == 198 && (second == 18 || second == 19)
                    || first == 198 && second == 51 && third == 100
                    || first == 203 && second == 0 && third == 113;
                if (first == 0 || first == 10 || first == 127 || first >= 224
                    || (first == 100 && second >= 64 && second <= 127)
                    || (first == 169 && second == 254)
                    || (first == 172 && second >= 16 && second <= 31)
                    || (first == 192 && second == 168)
                    || specialDocumentationOrInfrastructure)
                {
                    return false;
                }
                return true;
            }

            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                byte[] bytes = address.GetAddressBytes();
                bool globalUnicast = (bytes[0] & 0xe0) == 0x20;
                bool special2001Block =
                    bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] <= 0x01;
                bool documentation =
                    bytes[0] == 0x20 && bytes[1] == 0x01
                    && bytes[2] == 0x0d && bytes[3] == 0xb8;
                bool formerSixBone = bytes[0] == 0x3f && bytes[1] == 0xfe;
                bool additionalDocumentation =
                    bytes[0] == 0x3f && bytes[1] == 0xff && (bytes[2] & 0xf0) == 0;
                bool sixToFour = bytes[0] == 0x20 && bytes[1] == 0x02;
                if (!globalUnicast || special2001Block || documentation
                    || formerSixBone || additionalDocumentation || sixToFour
                    || address.Equals(IPAddress.IPv6Any)
                    || address.Equals(IPAddress.IPv6None)
                    || address.IsIPv6LinkLocal
                    || address.IsIPv6SiteLocal
                    || address.IsIPv6Multicast)
                {
                    return false;
                }
                return true;
            }

            return false;
        }
    }

    internal static class PathPolicy
    {
        private static readonly Regex DrivePathPattern = new Regex(
            "^[A-Za-z]:\\\\",
            RegexOptions.CultureInvariant);

        internal static string ResolveDownloadRoot(string value, string defaultRoot)
        {
            if (!string.Equals(value, RequestValidator.DefaultDownloadRootToken, StringComparison.Ordinal))
            {
                return NormalizeDownloadRoot(value);
            }

            string candidate = defaultRoot;
            if (string.IsNullOrWhiteSpace(candidate))
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (string.IsNullOrWhiteSpace(userProfile))
                {
                    throw new ValidationException("INVALID_DIRECTORY", "The default download directory is unavailable.");
                }
                candidate = Path.Combine(userProfile, "Downloads", "Jable");
            }

            try
            {
                Directory.CreateDirectory(candidate);
            }
            catch (ArgumentException)
            {
                throw new ValidationException("INVALID_DIRECTORY", "The default download directory is invalid.");
            }
            catch (IOException)
            {
                throw new ValidationException("INVALID_DIRECTORY", "The default download directory could not be created.");
            }
            catch (NotSupportedException)
            {
                throw new ValidationException("INVALID_DIRECTORY", "The default download directory is invalid.");
            }
            catch (UnauthorizedAccessException)
            {
                throw new ValidationException("INVALID_DIRECTORY", "The default download directory is not writable.");
            }

            return NormalizeDownloadRoot(candidate);
        }

        public static string NormalizeDownloadRoot(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 240
                || !DrivePathPattern.IsMatch(value)
                || value.StartsWith("\\\\", StringComparison.Ordinal)
                || value.IndexOf('"') >= 0
                || ContainsControl(value))
            {
                throw new ValidationException("INVALID_DIRECTORY", "The download directory is invalid.");
            }

            string[] originalParts = value.Substring(3).Split('\\');
            foreach (string part in originalParts)
            {
                if (part.Length == 0 || part == "." || part == "..")
                {
                    throw new ValidationException("INVALID_DIRECTORY", "The download directory contains unsafe segments.");
                }
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception exception)
            {
                if (exception is ArgumentException || exception is NotSupportedException || exception is PathTooLongException)
                {
                    throw new ValidationException("INVALID_DIRECTORY", "The download directory could not be normalized.");
                }
                throw;
            }

            string root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root)
                || fullPath.Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                || !Directory.Exists(fullPath))
            {
                throw new ValidationException("INVALID_DIRECTORY", "The download directory must be an existing subdirectory.");
            }

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(userProfile)
                && fullPath.Equals(userProfile.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                throw new ValidationException("INVALID_DIRECTORY", "The user profile root cannot be used as a download directory.");
            }

            string[] forbiddenRoots = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            };
            foreach (string forbiddenRoot in forbiddenRoots)
            {
                if (IsSameOrChild(fullPath, forbiddenRoot))
                {
                    throw new ValidationException("INVALID_DIRECTORY", "A protected system directory cannot be used.");
                }
            }

            return fullPath;
        }

        private static bool ContainsControl(string value)
        {
            foreach (char character in value)
            {
                if (char.IsControl(character))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsSameOrChild(string path, string possibleParent)
        {
            if (string.IsNullOrEmpty(possibleParent))
            {
                return false;
            }
            string parent = Path.GetFullPath(possibleParent).TrimEnd('\\') + "\\";
            string candidate = Path.GetFullPath(path).TrimEnd('\\') + "\\";
            return candidate.StartsWith(parent, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal static class FileNameSanitizer
    {
        private static readonly Regex WhitespacePattern = new Regex("\\s+", RegexOptions.CultureInvariant);
        private static readonly Regex ReservedNamePattern = new Regex(
            "^(CON|PRN|AUX|NUL|CONIN\\$|CONOUT\\$|COM(?:[1-9]|\\u00b9|\\u00b2|\\u00b3)|LPT(?:[1-9]|\\u00b9|\\u00b2|\\u00b3))(?:\\..*)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string NormalizeTitle(string value)
        {
            string source = string.IsNullOrWhiteSpace(value) ? "jable-video" : value.Normalize(NormalizationForm.FormC);
            StringBuilder builder = new StringBuilder(source.Length);
            foreach (char character in source)
            {
                UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(character);
                bool bidiControl = character >= '\u202a' && character <= '\u202e'
                    || character >= '\u2066' && character <= '\u2069';
                bool invalid = character < 32
                    || category == UnicodeCategory.Control
                    || bidiControl
                    || character == '<' || character == '>' || character == ':' || character == '"'
                    || character == '/' || character == '\\' || character == '|' || character == '?'
                    || character == '*';
                builder.Append(invalid ? '_' : character);
            }

            string result = WhitespacePattern.Replace(builder.ToString(), " ").Trim(' ', '.');
            if (result.StartsWith("-", StringComparison.Ordinal))
            {
                result = "_" + result.Substring(1);
            }
            if (result.Length == 0 || ReservedNamePattern.IsMatch(result))
            {
                result = "jable-video";
            }
            if (result.Length > 100)
            {
                result = result.Substring(0, 100).TrimEnd(' ', '.');
                if (result.Length > 0 && char.IsHighSurrogate(result[result.Length - 1]))
                {
                    result = result.Substring(0, result.Length - 1);
                }
            }
            return result;
        }
    }

    internal static class HashVerifier
    {
        public static void Verify(string path, string expectedSha256)
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("A required native dependency is missing.", path);
            }

            string actual;
            using (FileStream stream = File.OpenRead(path))
            using (SHA256 algorithm = SHA256.Create())
            {
                actual = BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-", string.Empty);
            }
            if (!actual.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("A native dependency failed its SHA-256 integrity check.");
            }
        }
    }

    internal static class WindowsCommandLine
    {
        public static string Join(IEnumerable<string> arguments)
        {
            List<string> quoted = new List<string>();
            foreach (string argument in arguments)
            {
                quoted.Add(QuoteArgument(argument));
            }
            return string.Join(" ", quoted.ToArray());
        }

        public static string QuoteArgument(string argument)
        {
            if (argument == null)
            {
                throw new ArgumentNullException("argument");
            }

            StringBuilder builder = new StringBuilder(argument.Length + 2);
            builder.Append('"');
            int backslashes = 0;
            foreach (char character in argument)
            {
                if (character == '\\')
                {
                    backslashes += 1;
                    continue;
                }

                if (character == '"')
                {
                    builder.Append('\\', backslashes * 2 + 1);
                    builder.Append('"');
                    backslashes = 0;
                    continue;
                }

                builder.Append('\\', backslashes);
                backslashes = 0;
                builder.Append(character);
            }
            builder.Append('\\', backslashes * 2);
            builder.Append('"');
            return builder.ToString();
        }
    }
}
