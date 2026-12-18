using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using TopLapRgb.Drivers.Tongfang;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class TongfangLeaseTests
{
    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-lease-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string LockPath(string dir, string name)
    {
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..16];
        return Path.Combine(dir, "lease-" + key + ".lock");
    }

    [Fact]
    public void DeviceLease_ResidualLockFile_AllowsReacquire()
    {
        string dir = CreateTempDir();
        string name = "TopLapRgb.Test." + Guid.NewGuid().ToString("N");
        try
        {
            Assert.True(TongfangDeviceLease.TryAcquire(name, TimeSpan.FromMilliseconds(500), dir, out var first, out _));
            string lockPath = LockPath(dir, name);
            Assert.True(File.Exists(lockPath));
            first!.Dispose();

            // 锁文件不删除，残留的 0 字节文件不阻塞后续获取。
            Assert.True(File.Exists(lockPath));
            Assert.Equal(0, new FileInfo(lockPath).Length);
            Assert.True(TongfangDeviceLease.TryAcquire(name, TimeSpan.FromMilliseconds(500), dir, out var second, out _));
            second!.Dispose();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DeviceLease_TotalWaitDoesNotExceedRequested()
    {
        string dir = CreateTempDir();
        string name = "TopLapRgb.Test." + Guid.NewGuid().ToString("N");
        string lockPath = LockPath(dir, name);
        using var mutexReady = new ManualResetEventSlim(false);
        using var mutexRelease = new ManualResetEventSlim(false);
        using var fileReady = new ManualResetEventSlim(false);
        using var fileRelease = new ManualResetEventSlim(false);

        // 命名互斥体被占用 1000ms，锁文件先被占用 300ms：锁文件释放后剩余等待应只有 ~200ms。
        var mutexThread = new Thread(() =>
        {
            using var mutex = new Mutex(false, "Global\\" + name);
            mutex.WaitOne();
            mutexReady.Set();
            mutexRelease.Wait();
            mutex.ReleaseMutex();
        }) { IsBackground = true };
        var fileThread = new Thread(() =>
        {
            using var file = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            fileReady.Set();
            fileRelease.Wait();
        }) { IsBackground = true };
        mutexThread.Start();
        fileThread.Start();
        Assert.True(mutexReady.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(fileReady.Wait(TimeSpan.FromSeconds(5)));
        try
        {
            var releaseFile = Task.Run(async () =>
            {
                await Task.Delay(300);
                fileRelease.Set();
            });

            var sw = Stopwatch.StartNew();
            bool acquired = TongfangDeviceLease.TryAcquire(name, TimeSpan.FromMilliseconds(500), dir, out var lease, out string message);
            sw.Stop();
            lease?.Dispose();

            Assert.False(acquired);
            Assert.Contains("另一个 TopLapRGB 实例", message);
            Assert.True(sw.ElapsedMilliseconds >= 450, $"提前返回：{sw.ElapsedMilliseconds}ms");
            Assert.True(sw.ElapsedMilliseconds < 650, $"总等待超过传入 wait：{sw.ElapsedMilliseconds}ms");
        }
        finally
        {
            fileRelease.Set();
            mutexRelease.Set();
            mutexThread.Join(TimeSpan.FromSeconds(5));
            fileThread.Join(TimeSpan.FromSeconds(5));
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
