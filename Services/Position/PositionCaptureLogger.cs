using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TrustSP.Services.Position
{
    /// <summary>
    /// 抓包定位专用日志：写到 Logs/CapturePosition_*.log，与通用 Log_*.txt 完全分离。
    /// 每次启动抓包新建一个独立文件；异步批量落盘，不阻塞抓包回调线程。
    /// </summary>
    internal sealed class PositionCaptureLogger : IDisposable
    {
        private readonly string _logDir;
        private readonly ConcurrentQueue<string> _queue = new();
        private readonly object _fileLock = new();
        private string? _currentFile;
        private volatile bool _disposed;
        private readonly Task _worker;

        public PositionCaptureLogger()
        {
            _logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
            if (!Directory.Exists(_logDir)) Directory.CreateDirectory(_logDir);
            _worker = Task.Run(RunAsync);
        }

        public string? CurrentFile => Volatile.Read(ref _currentFile);

        public void BeginSession(string description)
        {
            var file = Path.Combine(_logDir, $"CapturePosition_{DateTime.Now:yyyyMMdd_HHmmss_fff}.log");
            lock (_fileLock) { _currentFile = file; }
            WriteLine("=== 抓包定位会话开始 ===");
            WriteLine($"  时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
            WriteLine($"  {description}");
            WriteLine("  文件: " + file);
            WriteLine("  列: #帧号 prefix port field usedBits w X/Y/Z(世界cm) px/py(地图px) 区域");
            WriteLine("=== 数据 ===");
            Flush();
        }

        public void WriteLine(string text)
        {
            if (_disposed) return;
            _queue.Enqueue($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {text}");
        }

        public void WriteFrame(int frameNo, byte prefix, int port, int field,
                               int usedBits, int width, int x, int y, int z,
                               double px, double py, string area)
        {
            WriteLine($"#{frameNo,-5} prefix={prefix} port={port} field={field} " +
                      $"usedBits={usedBits} w={width} X={x} Y={y} Z={z} " +
                      $"px={px:F1} py={py:F1} area={area}");
        }

        public void Flush()
        {
            if (_queue.IsEmpty) return;
            lock (_fileLock)
            {
                var file = _currentFile;
                if (file == null) return;
                try
                {
                    using var sw = new StreamWriter(file, true);
                    while (_queue.TryDequeue(out var line)) sw.WriteLine(line);
                }
                catch { /* 日志写入失败不影响抓包 */ }
            }
        }

        private async Task RunAsync()
        {
            while (!_disposed)
            {
                Flush();
                await Task.Delay(500);
            }
            Flush();
        }

        public void Dispose()
        {
            if (_disposed) return;
            WriteLine("=== 会话结束 ===");
            _disposed = true;
            Flush();
            try { _worker.Wait(TimeSpan.FromSeconds(2)); } catch { }
        }
    }
}
