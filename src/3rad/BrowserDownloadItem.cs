using System.ComponentModel;
using System.IO;
using Microsoft.Web.WebView2.Core;

namespace ThreeRad;

internal sealed record DownloadHistoryEntry(
    string FilePath,
    string SourceUri,
    DateTime StartedAt,
    string State,
    long BytesReceived,
    ulong? TotalBytesToReceive,
    string? InterruptReason,
    bool FileDeleted = false);

internal sealed class BrowserDownloadItem : INotifyPropertyChanged
{
    private readonly CoreWebView2DownloadOperation? _operation;
    private string _state;
    private long _bytesReceived;
    private ulong? _totalBytesToReceive;
    private string? _interruptReason;
    private bool _canResume;
    private bool _fileDeleted;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string FilePath { get; }
    public string FileName => Path.GetFileName(FilePath);
    public string State => _state;
    public string SourceUri { get; }
    public DateTime StartedAt { get; }
    public string TypeLabel { get; }
    public string StatusText { get; private set; } = "Подготовка…";
    public DateTime StartedUtc => StartedAt.ToUniversalTime();
    public bool FileDeleted => _fileDeleted;
    public bool CanDeleteFile => !_fileDeleted && File.Exists(FilePath);
    public string DetailText { get; private set; } = "";
    public double Progress { get; private set; }
    public bool IsIndeterminate { get; private set; }
    /// <summary>Every byte is on disk. Windows may still check the file (scan, SmartScreen) before WebView2 reports it complete.</summary>
    public bool AllBytesReceived => _totalBytesToReceive is > 0UL && (ulong)_bytesReceived >= _totalBytesToReceive.Value;
    public bool CanOpen => !_fileDeleted && File.Exists(FilePath) &&
        (_state == nameof(CoreWebView2DownloadState.Completed) ||
         (_state == nameof(CoreWebView2DownloadState.InProgress) && AllBytesReceived));
    public bool CanReveal => Directory.Exists(Path.GetDirectoryName(FilePath));
    public bool CanCancel => _operation is not null && _state == nameof(CoreWebView2DownloadState.InProgress);
    public bool CanResume => _operation is not null && _canResume && _state == nameof(CoreWebView2DownloadState.Interrupted);

    public BrowserDownloadItem(CoreWebView2DownloadOperation operation, string filePath)
    {
        _operation = operation;
        FilePath = filePath;
        SourceUri = operation.Uri;
        StartedAt = DateTime.Now;
        TypeLabel = GetTypeLabel(filePath);
        _state = operation.State.ToString();
        Refresh();
    }

    public BrowserDownloadItem(DownloadHistoryEntry entry)
    {
        FilePath = entry.FilePath;
        SourceUri = entry.SourceUri;
        StartedAt = entry.StartedAt;
        TypeLabel = GetTypeLabel(entry.FilePath);
        _state = entry.State == nameof(CoreWebView2DownloadState.InProgress)
            ? nameof(CoreWebView2DownloadState.Interrupted)
            : entry.State;
        _bytesReceived = entry.BytesReceived;
        _totalBytesToReceive = entry.TotalBytesToReceive;
        _interruptReason = entry.InterruptReason;
        _fileDeleted = entry.FileDeleted;
        Refresh();
    }

    public void Refresh()
    {
        if (_operation is not null)
        {
            _state = _operation.State.ToString();
            _bytesReceived = _operation.BytesReceived;
            _totalBytesToReceive = _operation.TotalBytesToReceive;
            _interruptReason = _operation.InterruptReason.ToString();
            _canResume = _operation.CanResume;
        }

        // WebView2 reports "None" when there is no reason; that is not a reason to show.
        if (string.IsNullOrWhiteSpace(_interruptReason) || _interruptReason == "None")
            _interruptReason = null;
        // A file that has every byte but was reported as interrupted (no reason) is complete.
        if (_state == nameof(CoreWebView2DownloadState.Interrupted) && _interruptReason is null &&
            _totalBytesToReceive is > 0 && File.Exists(FilePath))
        {
            try
            {
                if ((ulong)new FileInfo(FilePath).Length == _totalBytesToReceive.Value)
                {
                    _state = nameof(CoreWebView2DownloadState.Completed);
                    _bytesReceived = (long)_totalBytesToReceive.Value;
                }
            }
            catch (IOException)
            {
                // The file is locked or moved; keep the reported state.
            }
        }

        StatusText = _fileDeleted ? "Файл удалён" : _state switch
        {
            nameof(CoreWebView2DownloadState.Completed) => "Завершено",
            nameof(CoreWebView2DownloadState.InProgress) when AllBytesReceived => "Проверка…",
            nameof(CoreWebView2DownloadState.InProgress) => "Загрузка",
            nameof(CoreWebView2DownloadState.Interrupted) => "Прервано",
            _ => _state
        };

        if (_state == nameof(CoreWebView2DownloadState.Completed))
        {
            Progress = 100;
            IsIndeterminate = false;
            DetailText = $"{FormatBytes(_bytesReceived)} · {StartedAt:dd.MM.yyyy HH:mm}";
        }
        else if (_state == nameof(CoreWebView2DownloadState.InProgress))
        {
            IsIndeterminate = _totalBytesToReceive is null or <= 0;
            Progress = _totalBytesToReceive is > 0
                ? Math.Clamp(_bytesReceived * 100d / _totalBytesToReceive.Value, 0, 100)
                : 0;
            DetailText = _totalBytesToReceive is > 0
                ? $"{FormatBytes(_bytesReceived)} из {FormatBytes(_totalBytesToReceive.Value)}"
                : $"{FormatBytes(_bytesReceived)} · размер неизвестен";
        }
        else
        {
            Progress = 0;
            IsIndeterminate = false;
            DetailText = string.IsNullOrWhiteSpace(_interruptReason)
                ? "Загрузка прервана"
                : $"Загрузка прервана · {_interruptReason}";
        }

        RaiseAllChanged();
    }

    public void Cancel() => _operation?.Cancel();
    public void Resume() => _operation?.Resume();

    public DownloadHistoryEntry ToHistory() => new(
        FilePath,
        SourceUri,
        StartedAt,
        _state,
        _bytesReceived,
        _totalBytesToReceive,
        _interruptReason,
        _fileDeleted);

    /// <summary>The file was deleted from disk; the list entry stays with a "Файл удалён" status.</summary>
    public void MarkFileDeleted()
    {
        _fileDeleted = true;
        Refresh();
    }

    private void RaiseAllChanged()
    {
        foreach (var name in new[]
        {
            nameof(FileName), nameof(State), nameof(StatusText), nameof(DetailText), nameof(Progress),
            nameof(IsIndeterminate), nameof(CanOpen), nameof(CanReveal), nameof(CanCancel), nameof(CanResume),
            nameof(CanDeleteFile), nameof(FileDeleted)
        })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private static string GetTypeLabel(string path)
    {
        var ext = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        return ext.Length is > 0 and <= 5 ? ext : "ФАЙЛ";
    }

    private static string FormatBytes(double bytes)
    {
        string[] units = ["Б", "КБ", "МБ", "ГБ"];
        double value = Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.#} {units[unit]}";
    }
}
