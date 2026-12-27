#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WinForms = System.Windows.Forms;

namespace YiKouTianYa.Saver
{
    /// <summary>调试目标屏幕：用物理像素坐标匹配动态桌面窗口，避免索引错位。</summary>
    internal sealed class DebugScreen
    {
        public string Label { get; set; } = "";
        public string BoundsToken { get; set; } = "";
        public int Left { get; set; }
        public int Top { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }

    internal static class DebugScreenList
    {
        public static List<DebugScreen> All()
        {
            var list = new List<DebugScreen>();
            try
            {
                foreach (WinForms.Screen screen in WinForms.Screen.AllScreens)
                {
                    var b = screen.Bounds;
                    list.Add(new DebugScreen
                    {
                        Left = b.Left,
                        Top = b.Top,
                        Width = b.Width,
                        Height = b.Height,
                        BoundsToken = b.Left + "," + b.Top + "," + b.Width + "," + b.Height,
                        Label = (screen.Primary ? "主屏" : "副屏") + " · " + b.Width + "×" + b.Height + " @" + b.Left + "," + b.Top
                    });
                }
            }
            catch (Exception ex) { Log.Error("枚举显示器失败", ex); }
            return list;
        }
    }

    /// <summary>设置页调试指令客户端：按行发送 SHOW/STOP 到动态桌面进程。</summary>
    internal sealed class DebugPipeClient : IDisposable
    {
        public const string PipeName = "YiKouTianYa.DebugPipe";
        private NamedPipeClientStream? _stream;
        private StreamWriter? _writer;

        public void SendShow(DebugScreen screen, string imagePath)
            => SendLine("SHOW|" + screen.BoundsToken + "|" + imagePath);

        public void SendStop(DebugScreen screen)
            => SendLine("STOP|" + screen.BoundsToken);

        private void SendLine(string line)
        {
            try
            {
                if (_writer == null) Connect();
                if (_writer == null) return;
                _writer.WriteLine(line);
                _writer.Flush();
                return;
            }
            catch
            {
                Close();
            }
            // 桌面进程可能刚重启或管道断开，重连后补发一次
            try
            {
                Connect();
                if (_writer == null) return;
                _writer.WriteLine(line);
                _writer.Flush();
            }
            catch
            {
                Close();
            }
        }

        private void Connect()
        {
            Close();
            var stream = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            try
            {
                stream.Connect(350);
            }
            catch
            {
                try { stream.Dispose(); } catch { }
                throw;
            }
            _stream = stream;
            _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
        }

        public void Close()
        {
            if (_writer != null)
            {
                try { _writer.Dispose(); } catch { }
                _writer = null;
            }
            if (_stream != null)
            {
                try { _stream.Dispose(); } catch { }
                _stream = null;
            }
        }

        public void Dispose() => Close();
    }

    /// <summary>动态桌面内调试指令接收端：命名管道逐行读取，回调交给 UI 线程处理。</summary>
    internal sealed class DebugPipeServer : IDisposable
    {
        private const int MaxClients = 8;
        private readonly Action<string> _onLine;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly List<NamedPipeServerStream> _activeServers = new List<NamedPipeServerStream>();
        private readonly object _sync = new object();
        private Task? _worker;

        public DebugPipeServer(Action<string> onLine)
        {
            _onLine = onLine;
        }

        public void Start()
        {
            if (_worker != null) return;
            _worker = Task.Run((Func<Task>)WorkerAsync);
        }

        private async Task WorkerAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    var server = new NamedPipeServerStream(DebugPipeClient.PipeName, PipeDirection.In, MaxClients,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    lock (_sync) _activeServers.Add(server);
                    await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                    // 每个客户端独立读循环，允许多个设置窗口/多个调试页同时连接
                    _ = Task.Run(() => ReadClientAsync(server));
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (_cts.IsCancellationRequested) break;
                    Log.Error("调试管道服务端异常", ex);
                    try { await Task.Delay(200, _cts.Token).ConfigureAwait(false); } catch { break; }
                }
            }
        }

        private async Task ReadClientAsync(NamedPipeServerStream server)
        {
            try
            {
                using (server)
                using (var reader = new StreamReader(server, Encoding.UTF8))
                {
                    string? line;
                    while (!_cts.IsCancellationRequested && (line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                    {
                        try { _onLine(line); } catch (Exception ex) { Log.Error("处理调试指令失败 line=" + line, ex); }
                    }
                }
            }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
            catch (Exception ex)
            {
                if (!_cts.IsCancellationRequested) Log.Error("调试管道客户端读取异常", ex);
            }
            finally
            {
                lock (_sync) _activeServers.Remove(server);
            }
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            List<NamedPipeServerStream> servers;
            lock (_sync)
            {
                servers = new List<NamedPipeServerStream>(_activeServers);
                _activeServers.Clear();
            }
            foreach (var server in servers)
            {
                try { server.Dispose(); } catch { }
            }
        }
    }
}
