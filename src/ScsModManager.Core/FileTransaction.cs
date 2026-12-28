using System.Text;
using System.Text.Json;

namespace ScsModManager.Core;

/// <summary>
/// Набор изменений на диске: либо все, либо ни одного. Каждый шаг сначала пишется в журнал,
/// поэтому незаконченную операцию можно отменить и после сбоя программы (Recover).
/// Удалённые файлы до Commit лежат в папке операции.
/// </summary>
public sealed class FileTransaction : IDisposable
{
    readonly string _dir;
    readonly FileStream _journal;
    readonly List<string[]> _steps = [];
    int _trash;
    bool _done;

    static string JournalPath(string dir) => Path.Combine(dir, "journal.jsonl");

    /// <param name="dir">Рабочая папка операций, одна на хранилище менеджера.</param>
    public FileTransaction(string dir)
    {
        Recover(dir);
        _dir = dir;
        Directory.CreateDirectory(dir);
        _journal = new FileStream(JournalPath(dir), FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    public void Create(string path, byte[] data)
    {
        RequireFree(path);
        MakeParent(path);
        Log("create", path);
        using var s = new FileStream(path, FileMode.CreateNew);
        s.Write(data);
    }

    public void Copy(string from, string to)
    {
        RequireFree(to);
        MakeParent(to);
        Log("create", to);
        File.Copy(from, to);
    }

    public void Move(string from, string to)
    {
        RequireFree(to);
        MakeParent(to);
        Log("move", from, to);
        File.Move(from, to);
    }

    public void Delete(string path) => Move(path, Path.Combine(_dir, "trash", (_trash++).ToString()));

    /// <summary>Убирает пустые папки от dir вверх, не доходя до stop.</summary>
    public void PruneEmpty(string dir, string stop)
    {
        while (dir.Length > stop.Length && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            Log("rmdir", dir);
            Directory.Delete(dir);
            dir = Path.GetDirectoryName(dir)!;
        }
    }

    public void Commit()
    {
        _journal.Dispose();
        File.Delete(JournalPath(_dir)); // с этого момента изменения окончательные
        _done = true;
        try { Directory.Delete(_dir, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (_done) return;
        _done = true;
        _journal.Dispose();
        Undo(_dir, _steps);
    }

    /// <summary>Отменяет операцию, прерванную сбоем. Возвращает true, если было что отменять.</summary>
    public static bool Recover(string dir)
    {
        if (!File.Exists(JournalPath(dir)))
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true); // мусор законченной операции
            return false;
        }
        var steps = new List<string[]>();
        foreach (var line in File.ReadAllLines(JournalPath(dir)))
        {
            // Оборванной может быть только последняя запись, а её шаг ещё не начинался
            try { steps.Add(JsonSerializer.Deserialize<string[]>(line)!); }
            catch (JsonException) { break; }
        }
        Undo(dir, steps);
        return true;
    }

    static void Undo(string dir, List<string[]> steps)
    {
        for (int i = steps.Count - 1; i >= 0; i--)
        {
            var s = steps[i];
            switch (s[0])
            {
                case "create": File.Delete(s[1]); break;
                case "move":
                    if (!File.Exists(s[2])) break;
                    if (File.Exists(s[1])) File.Delete(s[2]); // перенос между дисками оборвался, исходный цел
                    else File.Move(s[2], s[1]);
                    break;
                case "mkdir":
                    if (Directory.Exists(s[1]) && !Directory.EnumerateFileSystemEntries(s[1]).Any()) Directory.Delete(s[1]);
                    break;
                case "rmdir": Directory.CreateDirectory(s[1]); break;
            }
        }
        File.Delete(JournalPath(dir));
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    void MakeParent(string path)
    {
        var missing = new Stack<string>();
        for (var d = Path.GetDirectoryName(path); d != null && !Directory.Exists(d); d = Path.GetDirectoryName(d)) missing.Push(d);
        foreach (var d in missing)
        {
            Log("mkdir", d);
            Directory.CreateDirectory(d);
        }
    }

    static void RequireFree(string path)
    {
        if (File.Exists(path) || Directory.Exists(path)) throw new ModException(L.F($"Файл уже есть: {path}"));
    }

    void Log(params string[] step)
    {
        _journal.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(step) + "\n"));
        _journal.Flush(true);
        _steps.Add(step);
    }
}
