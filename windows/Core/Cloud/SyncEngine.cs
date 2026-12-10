namespace MoeOchistka.Core.Cloud;

public sealed class ScanReport
{
    public CompareResult Result { get; init; } = new();
    public int Skipped { get; init; }
    public Dictionary<string, string> Folders { get; init; } = new();
    public long MissingBytes => Result.Missing.Sum(f => f.Size);
}

public sealed class UploadReport
{
    public int Uploaded { get; set; }
    public long Bytes { get; set; }
    public List<string> Failed { get; } = new();
    public string? Stopped { get; set; }
}

/// <summary>Сверка и догрузка. Файлы на Диске не удаляются и не заменяются.</summary>
public sealed class SyncEngine
{
    private readonly DriveClient _drive;

    public SyncEngine(DriveClient drive) => _drive = drive;

    public async Task<ScanReport> ScanAsync(SyncPair pair, IProgress<string>? progress, CancellationToken ct)
    {
        var problem = CloudRules.LocalFolderProblem(pair.LocalPath);
        if (problem != null) throw new CloudException(problem);
        if (!Directory.Exists(pair.LocalPath)) throw new CloudException("Папки нет на компьютере: " + pair.LocalPath);
        progress?.Report("Читаю папку на компьютере…");
        var local = await Task.Run(() => CloudRules.EnumerateLocal(pair.LocalPath, ct), ct);
        progress?.Report("Читаю папку на Диске…");
        var (remote, folders) = await _drive.ListTreeAsync(pair.RemoteId, new Progress<string>(p => progress?.Report("Диск: " + p)), ct);
        progress?.Report("Сравниваю…");
        var res = await Task.Run(() => CloudRules.Compare(local.Files, remote, f => CloudRules.LocalMd5(f.FullPath), ct), ct);
        return new ScanReport { Result = res, Skipped = local.Skipped, Folders = folders };
    }

    /// <summary>Создаёт недостающие папки и догружает отсутствующие файлы по одному.</summary>
    public async Task<UploadReport> UploadAsync(SyncPair pair, IEnumerable<LocalFile> files, Dictionary<string, string> folders, IProgress<string>? progress, CancellationToken ct)
    {
        var rep = new UploadReport();
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!File.Exists(f.FullPath)) continue;
                var rel = CloudRules.RelKey(f.Rel);
                int slash = rel.LastIndexOf('/');
                var dir = slash < 0 ? "" : rel.Substring(0, slash);
                var name = slash < 0 ? rel : rel.Substring(slash + 1);
                var parent = await EnsureFolderAsync(pair.RemoteId, dir, folders, ct);
                progress?.Report("Загружаю: " + rel);
                await _drive.UploadNewAsync(f.FullPath, name, parent, null, ct);
                rep.Uploaded++;
                rep.Bytes += f.Size;
            }
            catch (CloudException e) when (e.Kind is "quota" or "invalid_grant" or "not_connected" or "forbidden" or "notfound")
            {
                rep.Stopped = e.Message;
                break;
            }
            catch (CloudException e)
            {
                rep.Failed.Add(f.Rel + ": " + e.Message);
            }
            catch (IOException e)
            {
                rep.Failed.Add(f.Rel + ": " + e.Message);
            }
            catch (UnauthorizedAccessException e)
            {
                rep.Failed.Add(f.Rel + ": " + e.Message);
            }
        }

        return rep;
    }

    private async Task<string> EnsureFolderAsync(string rootId, string rel, Dictionary<string, string> folders, CancellationToken ct)
    {
        if (rel.Length == 0) return rootId;
        string cur = "";
        string parent = rootId;
        foreach (var part in rel.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            cur = cur.Length == 0 ? part : cur + "/" + part;
            if (!folders.TryGetValue(cur, out var id))
            {
                id = await _drive.CreateFolderAsync(part, parent, ct);
                folders[cur] = id;
            }

            parent = id;
        }

        return parent;
    }
}

/// <summary>Автозагрузка: следит за папкой, ждёт пока файл перестанет меняться, затем догружает новые файлы. Работает, пока запущена программа.</summary>
public sealed class AutoSync : IDisposable
{
    private readonly SyncPair _pair;
    private readonly SyncEngine _engine;
    private readonly Action<string> _log;
    private readonly FileSystemWatcher _w;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _run = new(1, 1);
    private Timer? _timer;
    private Dictionary<string, string>? _folders;
    private HashSet<string>? _known;
    private DateTime _scanned;
    private readonly TimeSpan _settle;

    public AutoSync(SyncPair pair, SyncEngine engine, Action<string> log, TimeSpan? settle = null)
    {
        _pair = pair;
        _engine = engine;
        _log = log;
        _settle = settle ?? TimeSpan.FromSeconds(8);
        _w = new FileSystemWatcher(pair.LocalPath) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
        _w.Created += (_, e) => Queue(e.FullPath);
        _w.Renamed += (_, e) => Queue(e.FullPath);
        _w.Changed += (_, e) => Queue(e.FullPath);
        _w.EnableRaisingEvents = true;
    }

    public SyncPair Pair => _pair;

    public void Start()
    {
        _ = Task.Run(() => CatchUpAsync());
    }

    private async Task CatchUpAsync()
    {
        await _run.WaitAsync(_cts.Token);
        try
        {
            var rep = await RefreshAsync();
            if (rep.Result.Missing.Count > 0) await UploadAsync(rep.Result.Missing);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            _log("Автозагрузка: " + e.Message);
        }
        finally
        {
            _run.Release();
        }
    }

    private void Queue(string path)
    {
        if (_cts.IsCancellationRequested) return;
        lock (_gate)
        {
            _pending.Add(path);
            _timer?.Dispose();
            _timer = new Timer(_ => _ = Task.Run(FlushAsync), null, _settle, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task FlushAsync()
    {
        List<string> batch;
        lock (_gate)
        {
            batch = _pending.ToList();
            _pending.Clear();
        }

        var list = new List<LocalFile>();
        foreach (var p in batch)
        {
            try
            {
                var fi = new FileInfo(p);
                if (!fi.Exists || CloudRules.ShouldSkip(fi.Name, fi.Attributes)) continue;
                if (!IsStable(fi))
                {
                    Queue(p);
                    continue;
                }

                list.Add(new LocalFile(CloudRules.RelKey(Path.GetRelativePath(_pair.LocalPath, p)), p, fi.Length));
            }
            catch (Exception)
            {
            }
        }

        if (list.Count == 0) return;
        try
        {
            await _run.WaitAsync(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            // Полную сверку с Диском делаем редко (кэш на 10 минут), иначе каждый новый файл вызывал бы обход всего дерева.
            if (_folders == null || _known == null || DateTime.UtcNow - _scanned > TimeSpan.FromMinutes(10)) await RefreshAsync();
            list = list.Where(f => !_known!.Contains(f.Rel)).ToList();
            await UploadAsync(list);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            _log("Автозагрузка: " + e.Message);
        }
        finally
        {
            _run.Release();
        }
    }

    /// <summary>Заново сверяет папку с Диском и запоминает, какие файлы уже есть (по относительному пути, в любом виде: совпадающие и отличающиеся не трогаем).</summary>
    private async Task<ScanReport> RefreshAsync()
    {
        var rep = await _engine.ScanAsync(_pair, null, _cts.Token);
        _folders = rep.Folders;
        _known = new HashSet<string>(rep.Result.Same.Select(f => f.Rel).Concat(rep.Result.Different.Select(d => d.Local.Rel)), StringComparer.OrdinalIgnoreCase);
        _scanned = DateTime.UtcNow;
        return rep;
    }

    private static bool IsStable(FileInfo fi)
    {
        try
        {
            using var fs = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            return DateTime.UtcNow - fi.LastWriteTimeUtc > TimeSpan.FromSeconds(2);
        }
        catch (IOException)
        {
            return false;
        }
    }

    private async Task UploadAsync(List<LocalFile> files)
    {
        var rep = await _engine.UploadAsync(_pair, files, _folders ??= new(StringComparer.OrdinalIgnoreCase) { [""] = _pair.RemoteId }, null, _cts.Token);
        if (_known != null)
            foreach (var f in files) _known.Add(f.Rel);
        _log(rep.Stopped != null ? "Автозагрузка остановлена: " + rep.Stopped : $"Автозагрузка: загружено {rep.Uploaded}" + (rep.Failed.Count > 0 ? $", ошибок {rep.Failed.Count}" : ""));
    }

    public void Dispose()
    {
        _cts.Cancel();
        _w.Dispose();
        lock (_gate)
        {
            _timer?.Dispose();
        }
    }
}
