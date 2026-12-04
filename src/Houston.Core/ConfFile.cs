namespace Houston.Core;

/// <summary>
/// An Apollo (Sunshine) configuration file: one "key = value" per line, '#' starts a comment.
/// The lines are kept as they are, so a file written back differs only where a value was changed.
/// </summary>
public sealed class ConfFile {
    private readonly List<string> _lines;
    private readonly string _newline;

    private ConfFile(List<string> lines, string newline)
    {
        _lines = lines;
        _newline = newline;
    }

    public static ConfFile Empty() => new([], Environment.NewLine);

    public static ConfFile Parse(string text)
    {
        var newline = text.Contains("\r\n") ? "\r\n" : text.Contains('\n') ? "\n" : Environment.NewLine;
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return new ConfFile(lines, newline);
    }

    public static ConfFile Load(string path) => File.Exists(path) ? Parse(File.ReadAllText(path)) : Empty();

    public IEnumerable<KeyValuePair<string, string>> Entries =>
        _lines.Select(TryParse).Where(e => e != null).Select(e => e!.Value);

    /// <summary>The value of a key, or null when it is not set. As in Apollo, a later line wins.</summary>
    public string? Get(string key)
    {
        string? value = null;
        foreach (var line in _lines) {
            if (TryParse(line) is { } entry && entry.Key == key) value = entry.Value;
        }

        return value;
    }

    /// <summary>Sets a key on the line where it was first set, dropping any later lines that set it again.</summary>
    public void Set(string key, string value)
    {
        var text = $"{key} = {value}";
        var index = _lines.FindIndex(l => TryParse(l)?.Key == key);
        if (index < 0) {
            _lines.Add(text);
            return;
        }

        _lines[index] = text;
        for (var i = _lines.Count - 1; i > index; i--) {
            if (TryParse(_lines[i])?.Key == key) _lines.RemoveAt(i);
        }
    }

    public bool Remove(string key) => _lines.RemoveAll(l => TryParse(l)?.Key == key) > 0;

    public void InsertComment(string comment) => _lines.Insert(0, "# " + comment);

    public override string ToString() => _lines.Count == 0 ? "" : string.Join(_newline, _lines) + _newline;

    private static KeyValuePair<string, string>? TryParse(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed[0] == '#') return null;

        var equals = trimmed.IndexOf('=');
        if (equals <= 0) return null;

        return new KeyValuePair<string, string>(trimmed[..equals].Trim(), trimmed[(equals + 1)..].Trim());
    }
}
