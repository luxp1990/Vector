using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using Vector.Models;

namespace Vector.Services;

public class SettingsService : ISettingsService
{
    private readonly string _exeDir;
    private readonly string _appDataDir;
    private string _dataFolder;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private readonly SemaphoreSlim _logLock = new(1, 1);

    public string DataFolder => Volatile.Read(ref _dataFolder);

    public SettingsService(string dataFolder, string? exeDir = null, string? appDataDir = null)
    {
        _dataFolder = dataFolder;
        _exeDir = exeDir ?? AppPaths.GetExeDirectory();
        _appDataDir = appDataDir ?? AppPaths.GetAppDataDirectory();
        Directory.CreateDirectory(dataFolder);
    }

    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        var configPath = AppPaths.ConfigPathIn(DataFolder);
        try
        {
            if (!File.Exists(configPath)) return new AppSettings();
            var json = await File.ReadAllTextAsync(configPath, ct);
            var settings = JsonSerializer.Deserialize<AppSettings>(json);
            if (settings != null)
            {
                settings.LocalShortcuts ??= new System.Collections.ObjectModel.ObservableCollection<ShortcutConfig>();
                settings.Pin ??= new PinSettings();
                settings.Coexistence ??= new HotkeyCoexistenceSettings();
                if (string.IsNullOrWhiteSpace(settings.Language))
                    settings.Language = "zh-CN";
                settings.Version = Math.Max(settings.Version, 4);
                return settings;
            }

            // Deserialize returning null is still an unreadable config. Quarantine
            // before returning defaults so the next SaveAsync cannot wipe it.
            var nullBackup = TryQuarantineCorruptConfig(configPath);
            await LogAsync(nullBackup is null
                ? "加载配置失败: 配置文件无法解析为有效设置"
                : $"加载配置失败: 配置文件无法解析为有效设置；已隔离为 {Path.GetFileName(nullBackup)}", ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Returning defaults without moving the unreadable file aside would
            // let the next SaveAsync overwrite data that may still be recoverable.
            var backup = TryQuarantineCorruptConfig(configPath);
            await LogAsync(backup is null
                ? $"加载配置失败: {ex.Message}"
                : $"加载配置失败: {ex.Message}；已隔离为 {Path.GetFileName(backup)}", ct);
        }
        return new AppSettings();
    }

    /// <summary>
    /// Copy an unreadable config aside, then remove the original so a later save
    /// writes a fresh file instead of destroying the only remaining copy.
    /// Copy-then-delete keeps a backup even if deleting the original fails.
    /// </summary>
    private string? TryQuarantineCorruptConfig(string configPath)
    {
        try
        {
            if (!File.Exists(configPath))
                return null;

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var backup = $"{configPath}.corrupt-{stamp}";
            for (var n = 1; File.Exists(backup); n++)
                backup = $"{configPath}.corrupt-{stamp}-{n}";

            File.Copy(configPath, backup, overwrite: false);
            try { File.Delete(configPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            PreservePortableSentinelIfNeeded();
            return backup;
        }
        catch (Exception ex)
        {
            // Quarantine failure must not block startup; defaults still let the app run.
            Debug.WriteLine($"[Vector 配置隔离失败] {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Portable mode is selected when config.json sits beside the executable.
    /// After quarantining that file, leave Vector.portable so the next launch
    /// still uses the same folder instead of silently switching to AppData.
    /// </summary>
    private void PreservePortableSentinelIfNeeded()
    {
        try
        {
            if (!string.Equals(Path.GetFullPath(DataFolder), Path.GetFullPath(_exeDir), StringComparison.OrdinalIgnoreCase))
                return;

            var marker = Path.Combine(_exeDir, AppPaths.PortableMarkerFileName);
            if (!File.Exists(marker))
                File.WriteAllText(marker, string.Empty);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Vector 便携标记保留失败] {ex.GetType().Name}: {ex.Message}");
        }
    }

    public async Task<bool> SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        await _saveLock.WaitAsync(ct);
        try
        {
            await WriteConfigAsync(DataFolder, settings, ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await LogAsync($"保存配置失败: {ex.Message}", ct);
            return false;
        }
        finally { _saveLock.Release(); }
    }

    private static async Task WriteConfigAsync(string folder, AppSettings settings, CancellationToken ct)
    {
        var path = AppPaths.ConfigPathIn(folder);
        var temp = path + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(temp, json, ct);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal const long MaxLogBytes = 2 * 1024 * 1024;

    public async Task LogAsync(string msg, CancellationToken ct = default)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}{Environment.NewLine}";

        await _logLock.WaitAsync(ct);
        try
        {
            var logPath = AppPaths.LogPathIn(DataFolder);
            try { RotateLogIfNeeded(logPath); }
            catch (Exception rotateEx)
            {
                Debug.WriteLine($"[Vector 日志轮转失败] {rotateEx.GetType().Name}: {rotateEx.Message}");
            }
            await File.AppendAllTextAsync(logPath, line, ct);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Vector LogAsync 失败] {ex.GetType().Name}: {ex.Message} | 原消息: {msg}");
        }
        finally
        {
            _logLock.Release();
        }
    }

    // Tray process can run for weeks, and each MCP tool call appends a line.
    // Cap Vector.log at 2 MB and keep a single Vector.log.1 backup.
    private static void RotateLogIfNeeded(string logPath)
    {
        var info = new FileInfo(logPath);
        if (!info.Exists || info.Length <= MaxLogBytes)
            return;

        var backup = logPath + ".1";
        if (File.Exists(backup))
            File.Delete(backup);
        File.Move(logPath, backup);
    }

    // A save queued during migration must resolve its destination after this lock.
    public async Task SwitchPortableModeAsync(bool portable, AppSettings settings, CancellationToken ct = default)
    {
        await _saveLock.WaitAsync(ct);
        try
        {
            var target = portable ? _exeDir : _appDataDir;
            if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(DataFolder), StringComparison.OrdinalIgnoreCase))
                return;
            Directory.CreateDirectory(target);
            await WriteConfigAsync(target, settings, ct);
            // A config beside the executable is itself the portable sentinel.
            // On exit from portable mode, retire any legacy marker first: if
            // the move fails the original config still selects the old folder.
            if (!portable)
            {
                var exeConfig = AppPaths.ConfigPathIn(_exeDir);
                File.Delete(Path.Combine(_exeDir, AppPaths.PortableMarkerFileName));
                if (File.Exists(exeConfig))
                    File.Move(exeConfig, exeConfig + ".bak", overwrite: true);
            }
            Volatile.Write(ref _dataFolder, target);
        }
        finally { _saveLock.Release(); }
    }
}
