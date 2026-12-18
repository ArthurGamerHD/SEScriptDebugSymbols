using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VRage.FileSystem;

namespace ScriptDebugSymbols;

/// <summary>
/// Prefix remapping of mod source paths, so the PDB points at the real source instead of the deployed copy.
/// <para>
/// Per mod: a <c>debug-symbols-path.ini</c> (or <c>debug-symbol.local.ini</c>) anywhere between a script's folder and the mod root (the folder
/// holding <c>Data</c>):
/// <code>
/// [DebugSymbols]
/// ; maps the folder this ini is in
/// Path = /home/me/RiderProjects/MyMod/MyMod
///
/// [Map]
/// ; folders relative to this ini (or absolute) = real source folder
/// Data/Scripts/MyMod = /home/me/RiderProjects/MyMod/MyMod
/// </code>
/// </para>
/// <para>
/// Global fallback: <c>debug-source-map.ini</c> in the Space Engineers user data folder, with only a <c>[Map]</c> section of
/// absolute <c>/deployed/dir = /real/dir</c> entries.
/// </para>
/// Comments start with ; or #. The most specific (longest) match wins.
/// </summary>
internal static class SourceMap
{
    // .local.ini variant so generated, machine-specific files can be git-ignored with *.local.ini
    static readonly string[] ModFileNames = ["debug-symbols.ini", "debug-symbol.local.ini"];
    const string GlobalFileName = "debug-source-map.ini";
    const int MaxDepth = 12;

    // Windows paths are case-insensitive (c:\mods vs C:\Mods), Linux ones are not
    static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    static readonly (string from, string to)[] global = LoadGlobal();
    static readonly ConcurrentDictionary<string, (string from, string to)[]> modCache = new();

    public static string Map(string path)
    {
        if (string.IsNullOrEmpty(path))
            return path;

        string normalized = path.Replace('\\', '/');
        return Apply(normalized, FindModEntries(normalized)) ?? Apply(normalized, global) ?? path;
    }

    static string Apply(string path, (string from, string to)[] entries)
    {
        foreach ((string from, string to) in entries)
        {
            if (path.StartsWith(from, PathComparison))
                return Native(to + path.Substring(from.Length));
        }
        return null;
    }

    /// <summary>Walks up from the file to the mod root, collecting every debug-symbols-path.ini on the way.</summary>
    static (string, string)[] FindModEntries(string file)
    {
        string dir = Path.GetDirectoryName(file);
        return dir is null ? [] : modCache.GetOrAdd(dir, LoadModEntries);
    }

    static (string, string)[] LoadModEntries(string startDir)
    {
        List<(string, string)> result = [];
        string dir = startDir;
        for (int depth = 0; dir is not null && depth < MaxDepth; depth++)
        {
            foreach (string name in ModFileNames)
            {
                string ini = Path.Combine(dir, name);
                if (File.Exists(ini))
                    result.AddRange(Parse(ini, dir));
            }

            if (Directory.Exists(Path.Combine(dir, "Data")))
                break; // mod root

            dir = Path.GetDirectoryName(dir);
        }
        return Sort(result);
    }

    static (string, string)[] LoadGlobal()
    {
        string file = Path.Combine(MyFileSystem.UserDataPath, GlobalFileName);
        try
        {
            if (!File.Exists(file))
            {
                File.WriteAllLines(
                    file,
                    [
                        "; ScriptDebugSymbols source path remapping for client mods.",
                        "; Prefer a debug-symbols-path.ini inside the mod itself; this file is the fallback.",
                        "; Format: <deployed mod scripts folder> = <real source folder>",
                        "[Map]",
                        "; /home/me/.local/share/Steam/steamapps/common/SpaceEngineers/SpaceEngineers/Mods/MyMod/Data/Scripts/MyMod = /home/me/RiderProjects/MyMod/MyMod",
                    ]
                );
                return [];
            }
        }
        catch (Exception e)
        {
            Plugin.Log($"Failed to create {file}: {e.Message}");
            return [];
        }

        return Sort(Parse(file, baseDir: null));
    }

    /// <param name="baseDir">Folder of the ini, relative paths resolve against it; null for the global file (absolute only).</param>
    static List<(string, string)> Parse(string file, string baseDir)
    {
        List<(string, string)> result = [];
        try
        {
            string section = "";
            foreach (string raw in File.ReadAllLines(file))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] is ';' or '#')
                    continue;

                if (line[0] == '[' && line[^1] == ']')
                {
                    section = line[1..^1].Trim();
                    continue;
                }

                string[] parts = line.Split('=', 2);
                if (parts.Length != 2)
                    continue;

                string key = parts[0].Trim();
                string to = Unquote(parts[1].Trim());
                string from;

                if (section.Equals("Map", StringComparison.OrdinalIgnoreCase))
                    from = Unquote(key);
                else if (
                    section.Equals("DebugSymbols", StringComparison.OrdinalIgnoreCase)
                    && key.Equals("Path", StringComparison.OrdinalIgnoreCase)
                    && baseDir is not null
                )
                    from = baseDir;
                else
                    continue;

                from = from.Replace('\\', '/');
                if (!Path.IsPathRooted(from))
                {
                    if (baseDir is null)
                        continue;
                    from = Path.Combine(baseDir, from);
                }

                if (to.Length == 0)
                    continue;

                from = Dir(Path.GetFullPath(from));
                to = Dir(to);
                Plugin.Log($"Debug source map ({file}): {from} -> {to}");
                result.Add((from, to));
            }
        }
        catch (Exception e)
        {
            Plugin.Log($"Failed to read {file}: {e.Message}");
        }
        return result;
    }

    static string Unquote(string s) => s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s[1..^1] : s;

    static (string, string)[] Sort(List<(string from, string to)> entries) =>
        [.. entries.OrderByDescending(e => e.from.Length)];

    /// <summary>Matching is done on '/' paths; the PDB gets the OS's own separator back.</summary>
    static string Native(string p) => Path.DirectorySeparatorChar == '/' ? p : p.Replace('/', Path.DirectorySeparatorChar);

    static string Dir(string p) => p.Replace('\\', '/').TrimEnd('/') + '/';
}
