using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using MicaDesk.Helpers;

namespace MicaDesk.Models;

public enum FilePreviewKind
{
    None = 0,
    Image = 1,
    Text = 2,
    Pdf = 3,
    Media = 4
}

public sealed partial class RemoteFileItem : ObservableObject
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".ico", ".tif", ".tiff"
    };

    private static readonly HashSet<string> PdfExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".webm"
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg"
    };

    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json", ".xml", ".yaml", ".yml", ".toml", ".ini", ".conf", ".cfg", ".env",
        ".sh", ".bash", ".bat", ".ps1", ".py", ".js", ".ts", ".jsx", ".tsx",
        ".cs", ".java", ".c", ".cpp", ".h", ".hpp", ".go", ".rs", ".sql",
        ".html", ".htm", ".css", ".scss", ".vue"
    };

    private static readonly HashSet<string> PlainTextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".log", ".csv"
    };

    public string Name { get; init; } = string.Empty;

    public string FullPath { get; init; } = string.Empty;

    public bool IsDirectory { get; init; }

    public long SizeBytes { get; init; }

    public DateTime LastModified { get; init; }

    public string Extension => IsDirectory ? string.Empty : Path.GetExtension(Name);

    public FilePreviewKind PreviewKind
    {
        get
        {
            if (IsDirectory) return FilePreviewKind.None;
            string ext = Extension;
            if (string.IsNullOrEmpty(ext)) return FilePreviewKind.None;
            if (ImageExtensions.Contains(ext)) return FilePreviewKind.Image;
            if (PdfExtensions.Contains(ext)) return FilePreviewKind.Pdf;
            if (VideoExtensions.Contains(ext) || AudioExtensions.Contains(ext)) return FilePreviewKind.Media;
            if (PlainTextExtensions.Contains(ext) || CodeExtensions.Contains(ext)) return FilePreviewKind.Text;
            return FilePreviewKind.None;
        }
    }

    public bool IsVideo => !IsDirectory && VideoExtensions.Contains(Extension);

    public bool IsAudio => !IsDirectory && AudioExtensions.Contains(Extension);

    public bool CanInlinePreview => !IsDirectory && PreviewKind != FilePreviewKind.None;

    public string IconSymbolName
    {
        get
        {
            if (IsDirectory) return "Folder20";
            string ext = Extension;
            if (ImageExtensions.Contains(ext)) return "Image20";
            if (VideoExtensions.Contains(ext)) return "Video20";
            if (AudioExtensions.Contains(ext)) return "MusicNote120";
            if (PdfExtensions.Contains(ext)) return "DocumentPdf20";
            if (CodeExtensions.Contains(ext)) return "Code20";
            if (PlainTextExtensions.Contains(ext)) return "DocumentText20";
            return "Document20";
        }
    }

    public string DisplaySize => IsDirectory ? string.Empty : FormatHelper.FormatBytes(SizeBytes);

    public string DisplayModified => FormatHelper.FormatRemoteTimestamp(LastModified);

    [ObservableProperty]
    private bool _isConfirmingDelete;
}
