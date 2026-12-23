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
        try
        {
            var configPath = AppPaths.ConfigPathIn(DataFolder);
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
        }
        catch (Exception ex)
        {
            await LogAsync($"加载配置失败: {ex.Message}", ct);
        }
        return new AppSettings();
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

    public async Task LogAsync(string msg, CancellationToken ct = default)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}{Environment.NewLine}";

        await _logLock.WaitAsync(ct);
        try
        {
            await File.AppendAllTextAsync(AppPaths.LogPathIn(DataFolder), line, ct);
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
