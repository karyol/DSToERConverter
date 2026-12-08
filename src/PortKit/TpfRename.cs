using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using SoulsFormats;

internal static class TpfRename
{
    // ER suffix -> preferowane sufiksy zrodlowe (DS3)
    private static readonly Dictionary<string, string[]> Pref = new(StringComparer.OrdinalIgnoreCase)
    {
        ["_a"] = new[] { "_a" },
        ["_n"] = new[] { "_n" },
        ["_m"] = new[] { "_r", "_a" },
        ["_e"] = new[] { "_e", "_a" },
        ["_r"] = new[] { "_r", "_a" },
        ["_s"] = new[] { "_r", "_a" },
        ["_h"] = new[] { "_n", "_a" }
    };

    private const string Charset = @"[A-Za-z][A-Za-z0-9_ .]*";
    private const string Suf = @"_(a|n|r|m|e|s|v|d|h|1m|mask1)";

    private static readonly Regex WithExt = new(
        "^" + Charset + @"\.(tif|tpf|dds|png|bmp)$", RegexOptions.IgnoreCase);

    private static readonly Regex Bare = new(
        "^" + Charset + Suf + "$", RegexOptions.IgnoreCase);

    public static int Run(string[] argv)
    {
        var a = Args.Parse(argv);
        string convPath = a.Require("flver");
        string srcPath = a.Get("src") ?? convPath;
        string tpfPath = a.Require("tpf");
        string matsDir = a.Require("mats");
        string outPath = a.Require("out");

        var conv = FLVER2.Read(convPath);
        var srcFlver = convPath == srcPath ? conv : FLVER2.Read(srcPath);

        if (conv.Materials.Count != srcFlver.Materials.Count)
            throw new InvalidDataException(
                $"material count differs: {conv.Materials.Count} vs {srcFlver.Materials.Count}");

        var tpf = TPF.Read(tpfPath);
        var platform = Get(tpf, "Platform", default(TPF.TPFPlatform));

        var byStem = tpf.Textures.ToDictionary(
            t => Path.GetFileNameWithoutExtension(t.Name.Replace('\\', '/')),
            StringComparer.OrdinalIgnoreCase);

        var texByMat = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < conv.Materials.Count; i++)
        {
            string stem = Path.GetFileNameWithoutExtension(
                (conv.Materials[i].MTD ?? "").Replace('\\', '/'));
            texByMat[stem] = srcFlver.Materials[i].Textures
                .Select(t => Path.GetFileName((t.Path ?? "").Replace('\\', '/')))
                .Where(n => n.Length > 0)
                .ToList();
        }

        var result = new List<TPF.Texture>();
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int ok = 0, miss = 0, skipped = 0;

        foreach (string matbin in Directory.EnumerateFiles(matsDir, "*.matbin"))
        {
            string matStem = Path.GetFileNameWithoutExtension(matbin);

            if (!texByMat.TryGetValue(matStem, out var sources))
            {
                Console.Error.WriteLine($"  no FLVER material for {matStem}");
                miss++;
                continue;
            }

            foreach (string want in ExpectedTextures(matbin))
            {
                string? srcName = Pick(sources, SuffixOf(Path.GetFileNameWithoutExtension(want)));

                if (srcName == null)
                {
                    Console.WriteLine($"  {want}: skipped (shared)");
                    skipped++;
                    continue;
                }

                string srcStem = Path.GetFileNameWithoutExtension(srcName);
                if (!byStem.TryGetValue(srcStem, out var srcTex))
                {
                    Console.Error.WriteLine($"  {want}: source {srcName} not present in TPF");
                    miss++;
                    continue;
                }

                // matbin moze podawac nazwe bez rozszerzenia - wtedy bierzemy je ze zrodla
                string entry = Path.HasExtension(want) ? want : want + Path.GetExtension(srcName);

                if (!added.Add(entry))
                {
                    Console.WriteLine($"  {entry}: duplicate, first kept");
                    skipped++;
                    continue;
                }

                result.Add(Clone(srcTex, entry, platform));
                Console.WriteLine($"  {entry} <- {srcName}");
                ok++;
            }
        }

        tpf.Textures.Clear();
        foreach (var t in result)
            tpf.Textures.Add(t);

        tpf.Write(outPath);
        Console.WriteLine($"done: {ok} textures, {skipped} skipped, {miss} missing -> {outPath}");
        return ok > 0 ? 0 : 1;
    }

    private static IEnumerable<string> ExpectedTextures(string matbin)
    {
        byte[] data = File.ReadAllBytes(matbin);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // stringi UTF-16 leza pod roznymi offsetami - dekodujemy z 0 i z 1
        foreach (int shift in new[] { 0, 1 })
        {
            int len = (data.Length - shift) & ~1;
            if (len <= 0)
                continue;

            foreach (string raw in Encoding.Unicode.GetString(data, shift, len).Split('\0'))
            {
                if (!TryName(raw, out string n))
                    continue;
                if (seen.Add(n))
                    yield return n;
            }
        }

        foreach (string raw in Encoding.ASCII.GetString(data).Split('\0'))
        {
            if (!TryName(raw, out string n))
                continue;
            if (seen.Add(n))
                yield return n;
        }
    }

    private static bool TryName(string raw, out string name)
    {
        name = "";
        string s = raw.Trim();

        // chunk zaczyna sie od resztek prefiksu dlugosci
        int i = 0;
        while (i < s.Length && (s[i] > 0x7E || s[i] < 0x20))
            i++;
        s = s[i..].Trim();
        if (s.Length < 6 || s.Length > 96)
            return false;

        int idx = s.IndexOf(":\\", StringComparison.Ordinal);
        if (idx is > 0 and < 3)
            s = s[(idx - 1)..];

        name = Path.GetFileName(s.Replace('\\', '/'));
        return WithExt.IsMatch(name) || Bare.IsMatch(name);
    }

    private static string SuffixOf(string stem)
    {
        int us = stem.LastIndexOf('_');
        return us < 0 ? "" : stem[us..];
    }

    private static string? Pick(List<string> sources, string suffix)
    {
        if (!Pref.TryGetValue(suffix, out var prefs))
            prefs = new[] { "_a" };

        foreach (string p in prefs)
        {
            string? hit = sources.FirstOrDefault(s =>
                Path.GetFileNameWithoutExtension(s).EndsWith(p, StringComparison.OrdinalIgnoreCase));
            if (hit != null)
                return hit;
        }
        return null;
    }

    private static T Get<T>(object obj, string prop, T fallback)
    {
        try
        {
            PropertyInfo? p = obj.GetType().GetProperty(prop);
            return p?.GetValue(obj) is T v ? v : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static TPF.Texture Clone(TPF.Texture src, string name, TPF.TPFPlatform platform)
    {
        byte format = Get(src, "Format", (byte)0);
        byte flags1 = Get(src, "Flags1", (byte)0);

        var t = new TPF.Texture(name, format, flags1, src.Bytes, platform);

        foreach (PropertyInfo p in typeof(TPF.Texture)
                     .GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanWrite)
                continue;
            if (p.Name is nameof(TPF.Texture.Name) or nameof(TPF.Texture.Bytes)
                or "Format" or "Flags1" or "Platform")
                continue;
            try { p.SetValue(t, p.GetValue(src)); } catch { }
        }
        return t;
    }
}