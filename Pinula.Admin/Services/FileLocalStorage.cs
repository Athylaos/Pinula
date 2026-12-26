using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Pinula.Shared.Interface;

namespace Pinula.Admin.Services;

public sealed class FileLocalStorage : ILocalStorage
{
    private const string TokenKey = "auth_token";

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly string _path;

    public FileLocalStorage()
    {
        string folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            "Pinula.Admin");

        Directory.CreateDirectory(folder);
        _path = Path.Combine(folder, "storage.json");
    }

    public Task SaveTokenAsync(string token) => SetStringAsync(TokenKey, token);

    public Task<string?> GetTokenAsync() => GetStringAsync(TokenKey);

    public Task RemoveTokenAsync() => ChangeAsync(values => values.Remove(TokenKey));

    public Task SetStringAsync(string key, string value) => ChangeAsync(values => values[key] = value);

    public async Task<string?> GetStringAsync(string key)
    {
        await _lock.WaitAsync();
        try
        {
            return (await ReadAsync()).GetValueOrDefault(key);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task ChangeAsync(Action<Dictionary<string, string>> change)
    {
        await _lock.WaitAsync();
        try
        {
            Dictionary<string, string> values = await ReadAsync();
            change(values);
            await WriteAsync(values);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<Dictionary<string, string>> ReadAsync()
    {
        if (!File.Exists(_path)) return [];

        try
        {
            string json = await File.ReadAllTextAsync(_path);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private async Task WriteAsync(Dictionary<string, string> values)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };

        // the token must be readable only by the current user
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        await using var stream = new FileStream(_path, options);
        await JsonSerializer.SerializeAsync(stream, values);
    }
}
