using Serilog;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace InfoPanel.MpcBeFoobar2000Viewer.Servcies
{
    internal static class TcpPortHelper
    {
        private static readonly ILogger Logger = Serilog.Log.ForContext<MpcBeFoobar2000ViewerPlugin>();
        private static readonly ILogger PluginLogger = new DynamicLogLevelFilter(Logger);

        private const int AF_INET = 2;

        private enum TCP_TABLE_CLASS
        {
            TCP_TABLE_BASIC_LISTENER,
            TCP_TABLE_BASIC_CONNECTIONS,
            TCP_TABLE_BASIC_ALL,
            TCP_TABLE_OWNER_PID_LISTENER,
            TCP_TABLE_OWNER_PID_CONNECTIONS,
            TCP_TABLE_OWNER_PID_ALL,
            TCP_TABLE_OWNER_MODULE_LISTENER,
            TCP_TABLE_OWNER_MODULE_CONNECTIONS,
            TCP_TABLE_OWNER_MODULE_ALL
        }

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int dwOutBufLen, bool sort, int ipVersion, TCP_TABLE_CLASS tblClass, uint reserved);

        [StructLayout(LayoutKind.Sequential)]
        private struct MIB_TCPROW_OWNER_PID
        {
            public uint state;
            public uint localAddr;
            public uint localPort;
            public uint remoteAddr;
            public uint remotePort;
            public uint owningPid;
        }

        internal static int GetListeningProcessId(int port)
        {
            PluginLogger.VerboseWithMethod();
            int bufferSize = 0;
            const uint ERROR_INSUFFICIENT_BUFFER = 122;

            uint result = GetExtendedTcpTable(
                IntPtr.Zero,
                ref bufferSize,
                true,
                AF_INET,
                TCP_TABLE_CLASS.TCP_TABLE_OWNER_PID_LISTENER,
                0);

            if (result != ERROR_INSUFFICIENT_BUFFER)
            {
                Logger.Error("[TcpPortHelper] Failed to determine TCP table buffer size. Error code: {ErrorCode}", result);
                throw new Win32Exception(
                (int)result,
                "Failed to determine TCP table buffer size.");
            }

            IntPtr tablePtr = Marshal.AllocHGlobal(bufferSize);
            try
            {
                result = GetExtendedTcpTable(
                    tablePtr,
                    ref bufferSize,
                    true,
                    AF_INET,
                    TCP_TABLE_CLASS.TCP_TABLE_OWNER_PID_LISTENER,
                    0);
                if (result != 0)
                {
                    Logger.Error("[TcpPortHelper] Failed to get extended TCP table. Error code: {ErrorCode}", result);
                    return -1;
                }

                int rowCount = Marshal.ReadInt32(tablePtr);
                
                IntPtr rowPtr = IntPtr.Add(tablePtr, 4);
                int rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();
                for (int i = 0; i < rowCount; i++)
                {
                    MIB_TCPROW_OWNER_PID row = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(rowPtr);

                    ushort localPort = BinaryPrimitives.ReverseEndianness((ushort)row.localPort);

                    if (localPort == port)
                    {
                        return (int)row.owningPid;
                    }

                    rowPtr = IntPtr.Add(rowPtr, rowSize);
                }
                return -2;
            }
            finally
            {
                Marshal.FreeHGlobal(tablePtr);
            }
        }

        public static bool IsRemote(string host)
        {
            PluginLogger.VerboseWithMethod();
            if (string.IsNullOrEmpty(host))
                return true;

            string normalized = host.Trim().ToLowerInvariant();
            return normalized != "localhost" && normalized != "127.0.0.1";
        }

        public static async Task<IPAddress?> CheckTcpPortAsync(string host, int port, CancellationToken cancellationToken, int timeoutMs = 2000)
        {
            PluginLogger.VerboseWithMethod();
            IPAddress[] addresses;

            try
            {
                addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
            }
            catch (SocketException ex)
            {
                if (ex.SocketErrorCode == SocketError.HostNotFound)
                {
                    PluginLogger.Warning("Cannot resolve hostname : {host}", host);
                    return null;
                }
                else
                {
                    PluginLogger.Warning("Cannot resolve hostname : {ex}", ex.Message);
                    return null;
                }
            }

            foreach (var address in addresses)
            {
                if (address.AddressFamily != AddressFamily.InterNetwork) continue;

                using var client = new TcpClient(AddressFamily.InterNetwork);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(timeoutMs);

                try
                {
                    PluginLogger.Debug("Check connect : {address}:{port}", address, port);
                    await client.ConnectAsync(address, port, cts.Token);
                    return address;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    PluginLogger.Warning("Connection timeout. ({host}:{port}", host, port);
                }
                catch (SocketException)
                {
                    PluginLogger.Warning("Cannot connect remote host. ({host}:{port}", host, port);
                }
            }
            return null;
        }
    }
}

