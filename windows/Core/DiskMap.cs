namespace MoeOchistka.Core;

public sealed record MapNode(string Name, string Path, long Size, bool IsDir);

/// <summary>Размеры содержимого папки на один уровень вглубь (для карты диска). Ссылки не открываются.</summary>
public static class DiskMap
{
    private static readonly EnumerationOptions All = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    public static long DirSize(string dir, CancellationToken ct)
    {
        long s = 0;
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", All))
            {
                ct.ThrowIfCancellationRequested();
                s += f.Length;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
        }

        return s;
    }

    public static List<MapNode> Children(string path, CancellationToken ct, IProgress<int>? progress = null)
    {
        var result = new List<MapNode>();
        var dirs = new List<DirectoryInfo>();
        try
        {
            var di = new DirectoryInfo(path);
            foreach (var e in di.EnumerateFileSystemInfos())
            {
                if (e.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (e is FileInfo fi) result.Add(new MapNode(fi.Name, fi.FullName, fi.Length, false));
                else if (e is DirectoryInfo d) dirs.Add(d);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return result;
        }

        int done = 0;
        var bag = new System.Collections.Concurrent.ConcurrentBag<MapNode>();
        try
        {
            Parallel.ForEach(dirs, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, d =>
            {
                bag.Add(new MapNode(d.Name, d.FullName, DirSize(d.FullName, ct), true));
                progress?.Report(Interlocked.Increment(ref done));
            });
        }
        catch (AggregateException ae) when (ae.InnerExceptions.All(x => x is OperationCanceledException))
        {
            throw new OperationCanceledException(ct);
        }

        result.AddRange(bag);
        return result.Where(n => n.Size > 0).OrderByDescending(n => n.Size).ToList();
    }
}
