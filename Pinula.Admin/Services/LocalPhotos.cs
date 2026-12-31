using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pinula.Admin.Services;

public sealed class LocalPhotos(string folderName, int perItem)
{
    private readonly string _root = AppFolder.GetFile(folderName);

    public IReadOnlyList<string> GetFiles(Guid itemId)
    {
        string folder = GetFolder(itemId);
        return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.jpg").Order().ToList() : [];
    }

    public bool IsComplete(Guid itemId) => GetFiles(itemId).Count >= perItem;

    public async Task SaveAsync(Guid itemId, byte[] image, CancellationToken ct)
    {
        string path = Path.Combine(Directory.CreateDirectory(GetFolder(itemId)).FullName, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}.jpg");
        string temporaryPath = path + ".tmp";

        await File.WriteAllBytesAsync(temporaryPath, image, ct);
        File.Move(temporaryPath, path);
    }

    public void Delete(Guid itemId)
    {
        string folder = GetFolder(itemId);
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    public void DeleteAll()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private string GetFolder(Guid itemId) => Path.Combine(_root, itemId.ToString());
}
