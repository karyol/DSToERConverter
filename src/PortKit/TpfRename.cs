using System.Reflection;
using System.Text;
using SoulsFormats;

internal static class TpfRename
{
    // ER suffix -> preferowane sufiksy zrodlowe (DS3)
    private static readonly Dictionary<string, string[]> Pref = new(StringComparer.OrdinalIgnoreCase)
    {
        ["_a"] = new[] { "_a" },
        ["_n"] = new[] { "_n" },
        ["_m"] = new[] { "_r", "_s", "_a" },
        ["_e"] = new[] { "_e", "_a" },
        ["_r"] = new[] { "_s", "_r", "_a" },
        ["_s"] = new[] { "_s", "_a" },
        ["_h"] = new[] { "_n", "_a" }
    };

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

        var byName = tpf.Textures.ToDictionary(
            t => Path.GetFileName(t.Name.Replace('\\', '/')),
            StringComparer.OrdinalIgnoreCase);

        // MTD stem z konwersji -> tekstury zrodlowe o tym samym indeksie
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
        int ok = 0, miss = 0;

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
                string wantStem = Path.GetFileNameWithoutExtension(want);
                string? srcName = Pick(sources, SuffixOf(wantStem));

                if (srcName == null || !byName.TryGetValue(srcName, out var srcTex))
                {
                    Console.Error.WriteLine($"  {wantStem}: no source texture");
                    miss++;
                    continue;
                }

                result.Add(Clone(srcTex, wantStem + ".tpf", platform));
                Console.WriteLine($"  {wantStem}.tpf <- {srcName}");
                ok++;
            }
        }

        tpf.Textures.Clear();
        foreach (var t in result)
            tpf.Textures.Add(t);

        tpf.Write(outPath);
        Console.WriteLine($"done: {ok} textures, {miss} missing -> {outPath}");
        return ok > 0 ? 0 : 1;
    }

    private static IEnumerable<string> ExpectedTextures(string matbin)
    {
        byte[] data = File.ReadAllBytes(matbin);
        var sb = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (byte b in data)
        {
            if (b >= 0x20 && b < 0x7F)
            {
                sb.Append((char)b);
                continue;
            }

            string s = sb.ToString();
            sb.Clear();
            if (s.Length < 5)
                continue;

            string name = Path.GetFileName(s.Replace('\\', '/'));
            if (!name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase))
                continue;
            if (seen.Add(name))
                yield return name;
        }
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