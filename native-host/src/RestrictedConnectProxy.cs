using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace JableDownload.NativeHost
{
    internal sealed class ProxyRequestException : IOException
    {
        public int StatusCode { get; private set; }
        public string ReasonPhrase { get; private set; }

        public ProxyRequestException(int statusCode, string reasonPhrase)
            : base(reasonPhrase)
        {
            StatusCode = statusCode;
            ReasonPhrase = reasonPhrase;
        }
    }

    internal static class ConnectRequestPolicy
    {
        internal const int MaximumHeaderBytes = 8 * 1024;
        private const int MaximumHeaderLines = 64;

        public static string ParseHeader(byte[] header)
        {
            if (header == null || header.Length == 0 || header.Length > MaximumHeaderBytes)
            {
                throw new ProxyRequestException(431, "Request Header Fields Too Large");
            }

            for (int index = 0; index < header.Length; index += 1)
            {
                byte value = header[index];
                bool acceptedControl = value == (byte)'\r' || value == (byte)'\n' || value == (byte)'\t';
                if (value > 0x7e || (value < 0x20 && !acceptedControl))
                {
                    throw new ProxyRequestException(400, "Bad Request");
                }
            }

            string text = Encoding.ASCII.GetString(header);
            if (!text.EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                throw new ProxyRequestException(400, "Bad Request");
            }

            string[] lines = text.Substring(0, text.Length - 4).Split(
                new string[] { "\r\n" },
                StringSplitOptions.None);
            if (lines.Length < 2 || lines.Length > MaximumHeaderLines)
            {
                throw new ProxyRequestException(400, "Bad Request");
            }

            string[] requestLine = lines[0].Split(' ');
            if (requestLine.Length != 3
                || !requestLine[0].Equals("CONNECT", StringComparison.Ordinal)
                || !requestLine[2].Equals("HTTP/1.1", StringComparison.Ordinal))
            {
                throw new ProxyRequestException(405, "Method Not Allowed");
            }

            string host = ParseTarget(requestLine[1]);
            bool sawHost = false;
            bool sawContentLength = false;
            for (int index = 1; index < lines.Length; index += 1)
            {
                string line = lines[index];
                int colon = line.IndexOf(':');
                if (colon <= 0 || !IsHeaderName(line.Substring(0, colon)))
                {
                    throw new ProxyRequestException(400, "Bad Request");
                }

                string name = line.Substring(0, colon);
                string value = line.Substring(colon + 1).Trim(' ', '\t');
                if (name.Equals("Host", StringComparison.OrdinalIgnoreCase))
                {
                    if (sawHost || !HostHeaderMatches(value, host))
                    {
                        throw new ProxyRequestException(400, "Bad Request");
                    }
                    sawHost = true;
                }
                else if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    if (sawContentLength || !value.Equals("0", StringComparison.Ordinal))
                    {
                        throw new ProxyRequestException(400, "Bad Request");
                    }
                    sawContentLength = true;
                }
                else if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Expect", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ProxyRequestException(400, "Bad Request");
                }
            }

            if (!sawHost)
            {
                throw new ProxyRequestException(400, "Bad Request");
            }
            return host;
        }

        private static string ParseTarget(string target)
        {
            int colon = string.IsNullOrEmpty(target) ? -1 : target.LastIndexOf(':');
            if (colon <= 0
                || target.IndexOf(':') != colon
                || !target.Substring(colon + 1).Equals("443", StringComparison.Ordinal))
            {
                throw new ProxyRequestException(403, "Forbidden");
            }

            string host = target.Substring(0, colon);
            IPAddress literal;
            if (IPAddress.TryParse(host, out literal) || !IsStrictDnsHost(host))
            {
                throw new ProxyRequestException(403, "Forbidden");
            }
            return host.ToLowerInvariant();
        }

        private static bool HostHeaderMatches(string value, string host)
        {
            return value.Equals(host, StringComparison.OrdinalIgnoreCase)
                || value.Equals(host + ":443", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsStrictDnsHost(string host)
        {
            if (string.IsNullOrEmpty(host)
                || host.Length > 253
                || host.IndexOf('.') <= 0
                || host[host.Length - 1] == '.')
            {
                return false;
            }

            string[] labels = host.Split('.');
            bool finalLabelHasLetter = false;
            for (int labelIndex = 0; labelIndex < labels.Length; labelIndex += 1)
            {
                string label = labels[labelIndex];
                if (label.Length == 0 || label.Length > 63
                    || label[0] == '-' || label[label.Length - 1] == '-')
                {
                    return false;
                }

                for (int index = 0; index < label.Length; index += 1)
                {
                    char character = label[index];
                    bool letter = character >= 'a' && character <= 'z'
                        || character >= 'A' && character <= 'Z';
                    bool digit = character >= '0' && character <= '9';
                    if (!letter && !digit && character != '-')
                    {
                        return false;
                    }
                    if (labelIndex == labels.Length - 1 && letter)
                    {
                        finalLabelHasLetter = true;
                    }
                }
            }
            return finalLabelHasLetter;
        }

        private static bool IsHeaderName(string value)
        {
            if (value.Length == 0)
            {
                return false;
            }
            for (int index = 0; index < value.Length; index += 1)
            {
                char character = value[index];
                bool letter = character >= 'a' && character <= 'z'
                    || character >= 'A' && character <= 'Z';
                bool digit = character >= '0' && character <= '9';
                if (!letter && !digit && character != '-')
                {
                    return false;
                }
            }
            return true;
        }
    }

    internal sealed class RestrictedConnectProxy : IDisposable
    {
        private const int MaximumConcurrentConnections = 8;
        private const int MaximumResolvedAddresses = 16;
        private const int HeaderTimeoutMilliseconds = 5000;
        private const int DnsTimeoutMilliseconds = 5000;
        private const int ConnectTimeoutMilliseconds = 8000;
        private const int TunnelIdleTimeoutMilliseconds = 60000;
        private const int ShutdownWaitMilliseconds = 15000;

        private readonly TcpListener listener;
        private readonly Thread acceptThread;
        private readonly SemaphoreSlim connectionSlots =
            new SemaphoreSlim(MaximumConcurrentConnections, MaximumConcurrentConnections);
        private readonly object stateLock = new object();
        private readonly HashSet<TcpClient> sockets = new HashSet<TcpClient>();
        private readonly ManualResetEvent noActiveWorkers = new ManualResetEvent(true);
        private volatile bool stopping;
        private int activeWorkers;

        public RestrictedConnectProxy()
        {
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Server.ExclusiveAddressUse = true;
            listener.Start(MaximumConcurrentConnections);
            IPEndPoint endpoint = (IPEndPoint)listener.LocalEndpoint;
            Port = endpoint.Port;
            ListenAddress = endpoint.Address;

            acceptThread = new Thread(AcceptLoop);
            acceptThread.IsBackground = true;
            acceptThread.Name = "JableDownload restricted CONNECT proxy";
            acceptThread.Start();
        }

        public int Port { get; private set; }
        internal IPAddress ListenAddress { get; private set; }

        public string ProxyUrl
        {
            get { return "http://127.0.0.1:" + Port.ToString(); }
        }

        private void AcceptLoop()
        {
            while (!stopping)
            {
                TcpClient client = null;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch (SocketException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (!connectionSlots.Wait(0))
                {
                    SendError(client, 503, "Service Unavailable");
                    CloseSocket(client);
                    continue;
                }

                if (!RegisterWorker(client))
                {
                    CloseSocket(client);
                    connectionSlots.Release();
                    break;
                }

                bool queued = false;
                try
                {
                    queued = ThreadPool.QueueUserWorkItem(delegate { HandleClient(client); });
                }
                catch
                {
                    queued = false;
                }
                if (!queued)
                {
                    CloseSocket(client);
                    UnregisterWorker(client);
                    connectionSlots.Release();
                }
            }
        }

        private void HandleClient(TcpClient client)
        {
            TcpClient upstream = null;
            bool tunnelEstablished = false;
            try
            {
                ConfigureSocket(client, HeaderTimeoutMilliseconds);
                byte[] header = ReadHeader(client.GetStream());
                string host = ConnectRequestPolicy.ParseHeader(header);
                IPAddress[] addresses = ResolvePublicAddresses(host);
                upstream = ConnectToValidatedAddress(addresses);
                if (!RegisterSocket(upstream))
                {
                    throw new ObjectDisposedException("RestrictedConnectProxy");
                }

                WriteAscii(client.GetStream(), "HTTP/1.1 200 Connection Established\r\nConnection: close\r\n\r\n");
                tunnelEstablished = true;
                ConfigureSocket(client, TunnelIdleTimeoutMilliseconds);
                ConfigureSocket(upstream, TunnelIdleTimeoutMilliseconds);
                Tunnel(client, upstream);
            }
            catch (ProxyRequestException exception)
            {
                if (!tunnelEstablished)
                {
                    SendError(client, exception.StatusCode, exception.ReasonPhrase);
                }
            }
            catch
            {
                if (!tunnelEstablished)
                {
                    SendError(client, 502, "Bad Gateway");
                }
            }
            finally
            {
                CloseSocket(upstream);
                CloseSocket(client);
                UnregisterSocket(upstream);
                UnregisterWorker(client);
                connectionSlots.Release();
            }
        }

        private static byte[] ReadHeader(NetworkStream stream)
        {
            byte[] header = new byte[ConnectRequestPolicy.MaximumHeaderBytes];
            int length = 0;
            int terminatorState = 0;
            while (length < header.Length)
            {
                int value = stream.ReadByte();
                if (value < 0)
                {
                    throw new ProxyRequestException(400, "Bad Request");
                }
                header[length++] = (byte)value;

                if (terminatorState == 0)
                {
                    terminatorState = value == '\r' ? 1 : 0;
                }
                else if (terminatorState == 1)
                {
                    terminatorState = value == '\n' ? 2 : value == '\r' ? 1 : 0;
                }
                else if (terminatorState == 2)
                {
                    terminatorState = value == '\r' ? 3 : 0;
                }
                else
                {
                    if (value == '\n')
                    {
                        byte[] result = new byte[length];
                        Buffer.BlockCopy(header, 0, result, 0, length);
                        return result;
                    }
                    terminatorState = value == '\r' ? 1 : 0;
                }
            }
            throw new ProxyRequestException(431, "Request Header Fields Too Large");
        }

        private IPAddress[] ResolvePublicAddresses(string host)
        {
            ThrowIfStopping();

            IPAddress[] resolved;
            IAsyncResult operation = Dns.BeginGetHostAddresses(host, null, null);
            using (WaitHandle wait = operation.AsyncWaitHandle)
            {
                if (!wait.WaitOne(DnsTimeoutMilliseconds))
                {
                    throw new SocketException((int)SocketError.TimedOut);
                }
                resolved = Dns.EndGetHostAddresses(operation);
            }

            if (resolved == null || resolved.Length == 0 || resolved.Length > MaximumResolvedAddresses)
            {
                throw new SocketException((int)SocketError.HostNotFound);
            }

            List<IPAddress> accepted = new List<IPAddress>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (IPAddress item in resolved)
            {
                IPAddress address = item;
                if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv4MappedToIPv6)
                {
                    address = address.MapToIPv4();
                }
                if (!RequestValidator.IsPublicAddress(address))
                {
                    throw new ProxyRequestException(403, "Forbidden");
                }
                if (seen.Add(address.ToString()))
                {
                    accepted.Add(address);
                }
            }

            if (accepted.Count == 0)
            {
                throw new SocketException((int)SocketError.HostNotFound);
            }
            ThrowIfStopping();
            return accepted.ToArray();
        }

        private TcpClient ConnectToValidatedAddress(IPAddress[] addresses)
        {
            SocketException lastSocketError = null;
            foreach (IPAddress address in addresses)
            {
                ThrowIfStopping();
                TcpClient upstream = new TcpClient(address.AddressFamily);
                try
                {
                    ConfigureSocket(upstream, ConnectTimeoutMilliseconds);
                    IAsyncResult operation = upstream.BeginConnect(address, 443, null, null);
                    using (WaitHandle wait = operation.AsyncWaitHandle)
                    {
                        if (!wait.WaitOne(ConnectTimeoutMilliseconds))
                        {
                            throw new SocketException((int)SocketError.TimedOut);
                        }
                        upstream.EndConnect(operation);
                    }
                    ThrowIfStopping();
                    return upstream;
                }
                catch (SocketException exception)
                {
                    lastSocketError = exception;
                    CloseSocket(upstream);
                }
                catch
                {
                    CloseSocket(upstream);
                    throw;
                }
            }
            throw lastSocketError ?? new SocketException((int)SocketError.HostUnreachable);
        }

        private static void Tunnel(TcpClient client, TcpClient upstream)
        {
            NetworkStream clientStream = client.GetStream();
            NetworkStream upstreamStream = upstream.GetStream();
            Task clientToUpstream = Task.Factory.StartNew(
                delegate { CopyStream(clientStream, upstreamStream); },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            Task upstreamToClient = Task.Factory.StartNew(
                delegate { CopyStream(upstreamStream, clientStream); },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            Task[] copies = new Task[] { clientToUpstream, upstreamToClient };
            try
            {
                Task.WaitAny(copies);
            }
            finally
            {
                CloseSocket(client);
                CloseSocket(upstream);
                try
                {
                    Task.WaitAll(copies, 2000);
                }
                catch
                {
                }
            }
        }

        private static void CopyStream(Stream source, Stream destination)
        {
            byte[] buffer = new byte[32 * 1024];
            while (true)
            {
                int read = source.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    return;
                }
                destination.Write(buffer, 0, read);
                destination.Flush();
            }
        }

        private bool RegisterWorker(TcpClient client)
        {
            lock (stateLock)
            {
                if (stopping)
                {
                    return false;
                }
                sockets.Add(client);
                activeWorkers += 1;
                noActiveWorkers.Reset();
                return true;
            }
        }

        private bool RegisterSocket(TcpClient client)
        {
            lock (stateLock)
            {
                if (stopping)
                {
                    return false;
                }
                sockets.Add(client);
                return true;
            }
        }

        private void UnregisterWorker(TcpClient client)
        {
            lock (stateLock)
            {
                sockets.Remove(client);
                activeWorkers -= 1;
                if (activeWorkers == 0)
                {
                    noActiveWorkers.Set();
                }
            }
        }

        private void UnregisterSocket(TcpClient client)
        {
            if (client == null)
            {
                return;
            }
            lock (stateLock)
            {
                sockets.Remove(client);
            }
        }

        private void ThrowIfStopping()
        {
            if (stopping)
            {
                throw new ObjectDisposedException("RestrictedConnectProxy");
            }
        }

        private static void ConfigureSocket(TcpClient client, int timeoutMilliseconds)
        {
            client.NoDelay = true;
            client.ReceiveTimeout = timeoutMilliseconds;
            client.SendTimeout = timeoutMilliseconds;
        }

        private static void SendError(TcpClient client, int statusCode, string reasonPhrase)
        {
            if (client == null)
            {
                return;
            }
            try
            {
                client.SendTimeout = 1000;
                WriteAscii(
                    client.GetStream(),
                    "HTTP/1.1 " + statusCode.ToString() + " " + reasonPhrase
                    + "\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
            }
            catch
            {
            }
        }

        private static void WriteAscii(Stream stream, string value)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(value);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }

        private static void CloseSocket(TcpClient client)
        {
            if (client == null)
            {
                return;
            }
            try
            {
                client.Close();
            }
            catch
            {
            }
        }

        public void Dispose()
        {
            TcpClient[] openSockets;
            lock (stateLock)
            {
                if (stopping)
                {
                    return;
                }
                stopping = true;
                openSockets = new TcpClient[sockets.Count];
                sockets.CopyTo(openSockets);
            }

            try
            {
                listener.Stop();
            }
            catch
            {
            }
            foreach (TcpClient socket in openSockets)
            {
                CloseSocket(socket);
            }

            if (Thread.CurrentThread != acceptThread)
            {
                acceptThread.Join(2000);
            }
            noActiveWorkers.WaitOne(ShutdownWaitMilliseconds);
        }
    }
}
