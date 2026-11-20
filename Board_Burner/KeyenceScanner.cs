using System;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Board_Burner
{
    /// <summary>
    /// (คัดลอกจาก Themister_Real/KeyenceScanner.cs)
    /// รับบาร์โค้ดจาก Keyence SR-X100W ผ่าน TCP/IP (Data port, Default 9004)
    /// Scanner ส่งผลการอ่านเป็นข้อความ ASCII ปิดท้ายด้วย CR ทีละบรรทัด
    /// </summary>
    public sealed class KeyenceScanner : IDisposable
    {
        private const int ConnectTimeoutMs = 3000;

        private TcpClient client = null;
        private CancellationTokenSource ctsRead = null;

        // ถูกเรียกจาก Thread เบื้องหลัง (ไม่ใช่ UI Thread)
        public event Action<string> BarcodeReceived;
        public event Action Disconnected;

        public bool IsConnected { get; private set; }

        public async Task ConnectAsync(string ipAddress, int port)
        {
            Disconnect();

            var newClient = new TcpClient();
            try
            {
                Task connectTask = newClient.ConnectAsync(ipAddress, port);
                if (await Task.WhenAny(connectTask, Task.Delay(ConnectTimeoutMs)) != connectTask)
                {
                    throw new TimeoutException($"หมดเวลาเชื่อมต่อ ({ConnectTimeoutMs / 1000} วินาที)");
                }
                await connectTask;

                // ให้ตรวจจับได้เมื่อสาย LAN หลุดหรือ Scanner ดับ
                newClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                SetFastKeepAlive(newClient.Client);
            }
            catch
            {
                newClient.Close();
                throw;
            }

            client = newClient;
            ctsRead = new CancellationTokenSource();
            IsConnected = true;

            _ = Task.Run(() => ReadLoopAsync(client, ctsRead.Token));
        }

        public void Disconnect()
        {
            IsConnected = false;

            ctsRead?.Cancel();
            ctsRead = null;

            try { client?.Close(); } catch { }
            client = null;
        }

        private async Task ReadLoopAsync(TcpClient tcp, CancellationToken token)
        {
            var buffer = new byte[1024];
            var line = new StringBuilder();

            try
            {
                NetworkStream stream = tcp.GetStream();
                while (!token.IsCancellationRequested)
                {
                    int count = await stream.ReadAsync(buffer, 0, buffer.Length, token);
                    if (count == 0) break; // Scanner ปิดการเชื่อมต่อ

                    foreach (char ch in Encoding.ASCII.GetString(buffer, 0, count))
                    {
                        if (ch == '\r' || ch == '\n')
                        {
                            string text = line.ToString().Trim('\0', ' ');
                            line.Clear();
                            if (text.Length > 0) RaiseBarcodeReceived(text);
                        }
                        else
                        {
                            line.Append(ch);
                        }
                    }
                }
            }
            catch { }

            // หลุดเองโดยไม่ได้สั่ง Disconnect
            if (!token.IsCancellationRequested && ReferenceEquals(tcp, client))
            {
                Disconnect();
                Disconnected?.Invoke();
            }
        }

        /// <summary>
        /// ค่า KeepAlive ปกติของ Windows = เริ่มเช็กหลังเงียบ 2 ชั่วโมง → สายหลุด / Scanner ดับ ไฟยังเขียวนานมาก
        /// ตั้งเป็น: เงียบ 5 วินาทีเริ่มเช็ก, เช็กซ้ำทุก 1 วินาที (Windows ลอง 10 ครั้ง) → รู้ว่าหลุดภายใน ~15 วินาที
        /// </summary>
        private static void SetFastKeepAlive(Socket socket)
        {
            const uint idleMs = 5000, intervalMs = 1000;
            var values = new byte[12]; // struct tcp_keepalive { onoff, keepalivetime, keepaliveinterval }
            BitConverter.GetBytes(1u).CopyTo(values, 0);
            BitConverter.GetBytes(idleMs).CopyTo(values, 4);
            BitConverter.GetBytes(intervalMs).CopyTo(values, 8);
            try { socket.IOControl(IOControlCode.KeepAliveValues, values, null); }
            catch { /* ตั้งไม่ได้ → ใช้ KeepAlive ปกติ */ }
        }

        // Error จากฝั่งผู้รับ Event ต้องไม่ทำให้ Loop อ่านข้อมูลหยุด
        private void RaiseBarcodeReceived(string text)
        {
            try { BarcodeReceived?.Invoke(text); } catch { }
        }

        public void Dispose()
        {
            Disconnect();
        }
    }
}
