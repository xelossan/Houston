using System.Text;

namespace Houston.Core;

/// <summary>Windows command lines, split and quoted by the rules of the Microsoft C runtime.</summary>
public static class CommandLine {
    public static List<string> Split(string commandLine)
    {
        var args = new List<string>();
        var current = new StringBuilder();
        var i = 0;
        var n = commandLine.Length;

        // the program name: quotes group, backslashes are taken literally
        while (i < n && IsBlank(commandLine[i])) i++;
        if (i < n) {
            var quoted = false;
            while (i < n && (quoted || !IsBlank(commandLine[i]))) {
                if (commandLine[i] == '"') quoted = !quoted;
                else current.Append(commandLine[i]);
                i++;
            }

            args.Add(current.ToString());
        }

        while (true) {
            while (i < n && IsBlank(commandLine[i])) i++;
            if (i >= n) break;

            current.Clear();
            var quoted = false;
            while (i < n) {
                var c = commandLine[i];
                if (c == '\\') {
                    var start = i;
                    while (i < n && commandLine[i] == '\\') i++;
                    var count = i - start;

                    // backslashes escape only a following quote, and each other
                    if (i < n && commandLine[i] == '"') {
                        current.Append('\\', count / 2);
                        if (count % 2 == 1) {
                            current.Append('"');
                            i++;
                        }
                    }
                    else {
                        current.Append('\\', count);
                    }

                    continue;
                }

                if (c == '"') {
                    if (quoted && i + 1 < n && commandLine[i + 1] == '"') {
                        current.Append('"');
                        i += 2;
                        continue;
                    }

                    quoted = !quoted;
                    i++;
                    continue;
                }

                if (!quoted && IsBlank(c)) break;

                current.Append(c);
                i++;
            }

            args.Add(current.ToString());
        }

        return args;
    }

    public static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '"']) < 0) return argument;

        var result = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in argument) {
            if (c == '\\') {
                backslashes++;
                continue;
            }

            if (c == '"') result.Append('\\', backslashes * 2 + 1).Append('"');
            else result.Append('\\', backslashes).Append(c);
            backslashes = 0;
        }

        result.Append('\\', backslashes * 2).Append('"');
        return result.ToString();
    }

    /// <summary>
    /// The configuration file an Apollo command line names, as a full path; null when it names none
    /// and Apollo therefore uses its default sunshine.conf.
    /// </summary>
    public static string? ConfigFile(string commandLine, string workingDirectory)
    {
        var config = Split(commandLine).Skip(1).LastOrDefault(a => a.EndsWith(".conf", StringComparison.OrdinalIgnoreCase));
        return config == null ? null : Path.GetFullPath(Path.Combine(workingDirectory, config));
    }

    private static bool IsBlank(char c) => c is ' ' or '\t';
}
