using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;
using MicaDesk.Models;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace MicaDesk.Services;

public sealed class FilePreviewService
{
    public const int MaxTextPreviewBytes = 512 * 1024;
    public const long MaxImagePreviewBytes = 30L * 1024 * 1024;
    public const long MaxPdfPreviewBytes = 60L * 1024 * 1024;
    public const long MaxMediaPreviewBytes = 150L * 1024 * 1024;
    public const long MaxOpenExternalBytes = 200L * 1024 * 1024;

    private readonly SftpTransferService _transferService;
    private readonly string _cacheRoot;

    public FilePreviewService(SftpTransferService transferService)
    {
        _transferService = transferService;
        _cacheRoot = Path.Combine(Path.GetTempPath(), "MicaDeskPreview");
    }

    public string GetCacheFilePath(RemoteFileItem item)
    {
        string rawKey = $"{_transferService.ConnectionKey}|{item.FullPath}|{item.SizeBytes}|{item.LastModified.Ticks}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawKey));
        string hex = Convert.ToHexString(hash)[..24].ToLowerInvariant();
        string rawExt = string.IsNullOrWhiteSpace(item.Extension) ? ".bin" : item.Extension.ToLowerInvariant();
        var invalidChars = Path.GetInvalidFileNameChars();
        string safeExt = new string(rawExt.Where(c => c != ':' && !invalidChars.Contains(c)).ToArray());
        if (string.IsNullOrWhiteSpace(safeExt) || safeExt == ".")
        {
            safeExt = ".bin";
        }
        return Path.Combine(_cacheRoot, hex + safeExt);
    }

    public async Task<(string Content, bool IsTruncated)> LoadTextPreviewAsync(
        RemoteFileItem item,
        CancellationToken ct)
    {
        var (bytes, isTruncated) = await _transferService
            .ReadTextPreviewAsync(item.FullPath, MaxTextPreviewBytes, ct)
            .ConfigureAwait(false);

        string text = DecodeTextSafely(bytes);
        return (text, isTruncated);
    }

    public async Task<string> EnsureLocalCachedFileAsync(
        RemoteFileItem item,
        long maxBytes,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (item.SizeBytes > maxBytes)
        {
            throw new InvalidOperationException(
                $"文件过大（{item.DisplaySize}），超过在线预览上限（{maxBytes / (1024 * 1024)} MB），请直接下载到本地查看。");
        }

        Directory.CreateDirectory(_cacheRoot);
        string cachedPath = GetCacheFilePath(item);
        try
        {
            if (File.Exists(cachedPath) && new FileInfo(cachedPath).Length == item.SizeBytes)
            {
                progress?.Report(100);
                return cachedPath;
            }
        }
        catch (IOException) { }

        await _transferService.DownloadToTempFileAsync(item, cachedPath, progress, ct).ConfigureAwait(false);
        return cachedPath;
    }

    public async Task<(BitmapImage Image, uint TotalPages)> RenderPdfPageAsync(
        string localPdfPath,
        uint pageIndex,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var storageFile = await StorageFile.GetFileFromPathAsync(localPdfPath).AsTask(ct).ConfigureAwait(false);
        var pdfDoc = await PdfDocument.LoadFromFileAsync(storageFile).AsTask(ct).ConfigureAwait(false);
        uint totalPages = pdfDoc.PageCount;
        if (totalPages == 0)
        {
            throw new InvalidOperationException("PDF 文档为空。");
        }

        uint clampedIndex = Math.Min(pageIndex, totalPages - 1);
        using var page = pdfDoc.GetPage(clampedIndex);
        ct.ThrowIfCancellationRequested();

        var options = new PdfPageRenderOptions
        {
            DestinationWidth = (uint)Math.Clamp(page.Size.Width * 1.5, 600, 1600)
        };

        using var ras = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(ras, options).AsTask(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        using var netStream = ras.AsStreamForRead();
        netStream.Position = 0;
        using var mem = new MemoryStream();
        await netStream.CopyToAsync(mem, ct).ConfigureAwait(false);
        mem.Position = 0;

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = mem;
        bitmap.EndInit();
        bitmap.Freeze();

        return (bitmap, totalPages);
    }

    public static BitmapImage LoadBitmapFromLocalFile(string localPath)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(localPath, UriKind.Absolute);
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    public void CleanupCache()
    {
        try
        {
            if (Directory.Exists(_cacheRoot))
            {
                Directory.Delete(_cacheRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore files still locked by external viewer processes
        }
    }

    private static string DecodeTextSafely(byte[] bytes)
    {
        if (bytes.Length == 0) return string.Empty;

        // Check UTF-8 BOM
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        // Check UTF-32 BOM before UTF-16 LE BOM (FF FE 00 00 starts with FF FE)
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
        {
            return Encoding.UTF32.GetString(bytes, 4, bytes.Length - 4);
        }

        // Check UTF-16 BOM
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return strictUtf8.GetString(bytes);
        }
        catch
        {
            return Encoding.UTF8.GetString(bytes);
        }
    }
}
