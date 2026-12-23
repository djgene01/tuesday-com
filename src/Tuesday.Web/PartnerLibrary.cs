using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed record PartnerAsset(Guid Id, string Name, string Mime, DateTimeOffset Created, int Size, bool Own)
{
    public bool Image => Mime is "image/png" or "image/jpeg";
}

public sealed class PartnerLibrary(TuesdayDbContext db, ITenantContext tenant, PartnerAccess access)
{
    private const int Limit = 8 * 1024 * 1024;

    public async Task<List<PartnerAsset>> ListAsync(Guid partnerId)
    {
        if (!await access.CanAccessAsync(partnerId)) return [];

        return await db.Set<PartnerFile>().AsNoTracking()
            .Where(f => f.PartnerId == partnerId)
            .OrderByDescending(f => f.Created)
            .Select(f => new PartnerAsset(f.Id, f.Name, f.Mime, f.Created, f.Bytes.Length, f.UploaderId == tenant.UserId))
            .ToListAsync();
    }

    public async Task<PartnerFile?> ReadAsync(Guid partnerId, Guid fileId)
    {
        if (!await access.CanAccessAsync(partnerId)) return null;
        return await db.Set<PartnerFile>().AsNoTracking()
            .SingleOrDefaultAsync(f => f.Id == fileId && f.PartnerId == partnerId);
    }

    public async Task<string?> UploadAsync(Guid partnerId, IFormFile? file, CancellationToken token)
    {
        if (tenant.UserId is not Guid user || tenant.TenantId is not Guid company || !await access.CanAccessAsync(partnerId))
            return "Workspace unavailable.";
        if (file == null || file.Length is <= 0 or > Limit) return "Choose a non-empty file up to 8 MB.";
        var name = Path.GetFileName(file.FileName.Replace('\\', '/')).Trim();
        if (name.Length is 0 or > 180 || name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            return "Choose a file with a shorter, plain filename.";

        using var stream = new MemoryStream((int)file.Length);
        await file.CopyToAsync(stream, token);
        var bytes = stream.ToArray();
        var mime = Detect(name, bytes);
        if (mime == null) return "Choose a PNG, JPEG or PDF with the correct filename extension.";
        db.Add(new PartnerFile
        {
            TenantId = company, PartnerId = partnerId, UploaderId = user,
            Name = name, Mime = mime, Bytes = bytes
        });
        await db.SaveChangesAsync(token);
        return null;
    }

    private static string? Detect(string name, ReadOnlySpan<byte> data) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" when data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) => "image/png",
        ".jpg" or ".jpeg" when data.StartsWith(new byte[] { 255, 216, 255 }) => "image/jpeg",
        ".pdf" when data.StartsWith("%PDF-"u8) => "application/pdf",
        _ => null
    };

    public async Task<bool> RemoveAsync(Guid partnerId, Guid fileId)
    {
        if (tenant.UserId is not Guid user || !await access.CanAccessAsync(partnerId)) return false;
        var file = await db.Set<PartnerFile>().SingleOrDefaultAsync(f => f.Id == fileId && f.PartnerId == partnerId);
        if (file == null || (file.UploaderId != user && !await access.CanEditAsync(partnerId))) return false;

        db.Remove(file);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { return false; }
        return true;
    }
}

public static class PartnerLibraryRoutes
{
    public static void MapPartnerFiles(this WebApplication app)
    {
        var files = app.MapGroup("/partners/{partnerId:guid}/files/{fileId:guid}")
            .RequireAuthorization("capability:ViewWorkspace").ExcludeFromDescription();
        files.MapGet("", (Guid partnerId, Guid fileId, HttpContext http, PartnerLibrary library) =>
            ServeAsync(partnerId, fileId, http, library, false));
        files.MapGet("/preview", (Guid partnerId, Guid fileId, HttpContext http, PartnerLibrary library) =>
            ServeAsync(partnerId, fileId, http, library, true));
    }

    private static async Task<IResult> ServeAsync(Guid partnerId, Guid fileId, HttpContext http, PartnerLibrary library, bool preview)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        var file = await library.ReadAsync(partnerId, fileId);
        if (file == null) return Results.NotFound();
        if (!preview) return Results.File(file.Bytes, "application/octet-stream", file.Name);
        return file.Mime is "image/png" or "image/jpeg"
            ? Results.File(file.Bytes, file.Mime)
            : Results.NotFound();
    }
}
