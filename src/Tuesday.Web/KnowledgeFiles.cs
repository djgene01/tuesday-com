using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Web;

public sealed record KnowledgeUpload(string Name, byte[] Bytes);
public sealed record KnowledgeFile(Guid Id, string Name, int Size);
public sealed record KnowledgeFileChanges(KnowledgeUpload[] Uploads, Guid[] Deletions);

public sealed partial class KnowledgeDesk
{
    private static string Manifest(Guid entry) => $"kfiles:{entry:N}";
    private static string Blob(Guid id) => $"kblob:{id:N}";
    public const int MaxFileSize = 5 * 1024 * 1024;
    public const int MaxFiles = 5;
    public const int MaxTotalSize = 10 * 1024 * 1024;

    public async Task<KnowledgeFile[]> FilesAsync(Guid entryId)
    {
        var key = Manifest(entryId);
        var json = await db.IntegrationSettings.AsNoTracking()
            .Where(x => x.Provider == key && Visible.Any(e => e.Id == entryId))
            .Select(x => x.ProtectedData).SingleOrDefaultAsync();
        return json == null ? [] : JsonSerializer.Deserialize<KnowledgeFile[]>(json)!;
    }

    public async Task<KnowledgeUpload?> DownloadAsync(Guid entryId, Guid fileId)
    {
        var file = (await FilesAsync(entryId)).SingleOrDefault(x => x.Id == fileId);
        if (file == null) return null;
        var key = Blob(file.Id);
        var data = await db.IntegrationSettings.AsNoTracking()
            .Where(x => x.Provider == key && Visible.Any(e => e.Id == entryId))
            .Select(x => x.ProtectedData).SingleOrDefaultAsync();
        return data == null ? null : new(file.Name,Convert.FromBase64String(data));
    }

    // Save manifest, payloads, approval state and revision in the same EF transaction.
    private async Task<string?> StageFiles(Guid entryId, KnowledgeFileChanges changes)
    {
        var key = Manifest(entryId);
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == key);
        List<KnowledgeFile> files = row == null ? [] : JsonSerializer.Deserialize<List<KnowledgeFile>>(row.ProtectedData)!;
        var removed = files.Where(x => changes.Deletions.Contains(x.Id)).ToArray();
        if (removed.Length != changes.Deletions.Length) return "Attachment list changed. Refresh and retry.";
        files.RemoveAll(x => changes.Deletions.Contains(x.Id));
        if (files.Count + changes.Uploads.Length > MaxFiles ||
            files.Sum(x => x.Size) + changes.Uploads.Sum(x => x.Bytes.LongLength) > MaxTotalSize)
            return "Keep up to five attachments totalling 10 MB per entry.";
        foreach (var upload in changes.Uploads)
        {
            if (!ValidFile(upload))
                return "Choose a non-empty PDF, DOCX, XLSX, PPTX, UTF-8 TXT, MD or CSV up to 5 MB with a simple filename.";
            if (files.Any(x => x.Name.Equals(upload.Name,StringComparison.OrdinalIgnoreCase)))
                return "Duplicate attachment name. Remove the old file to replace it.";
            files.Add(new(Guid.CreateVersion7(),upload.Name,upload.Bytes.Length));
        }

        IntegrationSetting Add(string provider, string content)
        {
            var item = new IntegrationSetting { TenantId = tenant.TenantId!.Value, Provider = provider,
                Updated = DateTimeOffset.UtcNow, Revision = 1, ProtectedData = content };
            db.Add(item);
            return item;
        }
        foreach (var file in removed)
        {
            var blob = Blob(file.Id);
            var old = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == blob);
            if (old != null) db.Remove(old);
        }
        foreach (var upload in changes.Uploads)
            Add(Blob(files.Single(x => x.Name == upload.Name).Id),Convert.ToBase64String(upload.Bytes));
        if (row == null) Add(key,JsonSerializer.Serialize(files));
        else if (files.Count == 0) db.Remove(row);
        else
        {
            row.ProtectedData = JsonSerializer.Serialize(files);
            row.Revision++;
            row.Updated = DateTimeOffset.UtcNow;
        }
        return null;
    }

    private static bool ValidFile(KnowledgeUpload upload)
    {
        var (name,bytes) = upload;
        if (bytes.Length is 0 or > MaxFileSize || name.Length is 0 or > 120 || name.StartsWith('.') ||
            name != name.Trim() || name.Any(c => !(char.IsLetterOrDigit(c) || " ._()-".Contains(c)))) return false;
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (ext == ".pdf") return bytes.AsSpan().StartsWith("%PDF-"u8);
        if (ext is ".txt" or ".csv" or ".md")
        {
            try { return !bytes.Contains((byte)0) && new UTF8Encoding(false,true).GetCharCount(bytes) > 0; }
            catch (DecoderFallbackException) { return false; }
        }
        var part = ext switch
        {
            ".docx" => "word/document.xml", ".xlsx" => "xl/workbook.xml", ".pptx" => "ppt/presentation.xml", _ => null
        };
        if (part == null || !bytes.AsSpan().StartsWith("PK\u0003\u0004"u8)) return false;
        try
        {
            using var archive = new ZipArchive(new MemoryStream(bytes),ZipArchiveMode.Read);
            return archive.Entries.Count <= 2000 && archive.GetEntry("[Content_Types].xml") != null &&
                archive.GetEntry(part) != null && !archive.Entries.Any(x =>
                    x.FullName.EndsWith("vbaProject.bin",StringComparison.OrdinalIgnoreCase));
        }
        catch (InvalidDataException) { return false; }
    }
}
