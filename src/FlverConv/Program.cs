// FlverConv — konwersja FLVER 0x20014 (DS3) -> 0x2001A (ER)
// Użycie: FlverConv <in.flver> <out.flver> <matmap.csv> [--model 9010] [--bones-map plik.csv] [--dedupe]
//         FlverConv <in.flver> --dump-bones <plik.txt>
using SoulsFormats;
using System.Globalization;
using System.Text;

internal static class Program
{
    private const int SrcVersion = 0x20014;
    private const int DstVersion = 0x2001A;

    private static readonly string[] BoneOnlyHints =
    {
        "Finger", "Collar", "Lip", "Cheek", "Jaw", "Tongue", "Blink", "Brow",
        "Nostril", "Eye", "Ear", "Shoulder", "Elbow", "Wing"
    };

    private static int Main(string[] args)
    {
        if (args.Length < 1)
        {
            Usage();
            return 2;
        }

        string inPath = args[0];
        if (!File.Exists(inPath))
        {
            Console.Error.WriteLine($"brak pliku wejściowego: {Path.GetFullPath(inPath)}");
            return 2;
        }

        string? dumpPath = GetOpt(args, "--dump-bones");
        if (dumpPath != null)
        {
            DumpBones(inPath, dumpPath);
            return 0;
        }

        if (args.Length < 3)
        {
            Usage();
            return 2;
        }

        string outPath = args[1];
        string mapPath = args[2];
        bool dedupe = HasFlag(args, "--dedupe");
        string? bonesMapPath = GetOpt(args, "--bones-map");

        int model;
        try
        {
            string? modelArg = GetOpt(args, "--model");
            model = modelArg != null
                ? ParseModel(modelArg)
                : ParseModel(Path.GetFileNameWithoutExtension(outPath));
        }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }

        FLVER2 f = FLVER2.Read(inPath);
        if (f.Header.Version != SrcVersion)
            Console.Error.WriteLine($"uwaga: wersja {f.Header.Version:X}, oczekiwano {SrcVersion:X}");

        Console.WriteLine($"model docelowy: c{model:D4}");
        Console.WriteLine($"tryb stringów wejścia: Unicode={f.Header.Unicode}");

        FixShiftJisNames(f);
        f.Header.Version = DstVersion;
        f.Header.Unicode = true;
        f.Header.BigEndian = false;

        // --- bones-map: przed flagami, żeby DummyOwner liczyło się z docelowych nazw ---
        if (bonesMapPath != null)
        {
            if (!File.Exists(bonesMapPath))
            {
                Console.Error.WriteLine($"brak pliku bones-map: {Path.GetFullPath(bonesMapPath)}");
                return 2;
            }
            ApplyBoneMap(f, bonesMapPath, dedupe);
        }

        var map = LoadMatMap(mapPath);
        Console.WriteLine($"matmap: wczytano {map.Count} wpisów");

        var meshNodes = new HashSet<int>(f.Meshes.Select(m => m.NodeIndex));
        var dummyParents = new HashSet<int>(f.Dummies
            .Select(d => (int)d.ParentBoneIndex).Where(i => i >= 0));

        int disabledFirst = FindDisabledBlockStart(f);

        // --- flagi węzłów ---
        for (int i = 0; i < f.Nodes.Count; i++)
        {
            FLVER.Node n = f.Nodes[i];

            if (disabledFirst >= 0 && i >= disabledFirst)
            {
                n.Flags = FLVER.Node.NodeFlags.Disabled;
                continue;
            }

            bool leafByName = BoneOnlyHints.Any(h =>
                n.Name.IndexOf(h, StringComparison.OrdinalIgnoreCase) >= 0);
            bool branching = f.Nodes.Any(o => o.ParentIndex == i) || dummyParents.Contains(i);

            if (meshNodes.Contains(i))
            {
                n.Flags = FLVER.Node.NodeFlags.Mesh;
                if (!leafByName && branching)
                    n.Flags |= FLVER.Node.NodeFlags.DummyOwner;
                continue;
            }

            n.Flags = FLVER.Node.NodeFlags.Bone;
            if (!leafByName && branching)
                n.Flags |= FLVER.Node.NodeFlags.DummyOwner;
        }

        // --- GX ---
        f.GXLists.Clear();
        int gxCount = 1;
        foreach (var e in map.Values)
            if (e.GX + 1 > gxCount)
                gxCount = e.GX + 1;
        for (int i = 0; i < gxCount; i++)
            f.GXLists.Add(new FLVER2.GXList());

        // --- materiały ---
        string[] keys = f.Materials.Select(m => Path.GetFileName(m.MTD ?? "")).ToArray();
        int unmatched = 0;

        for (int i = 0; i < f.Materials.Count; i++)
        {
            FLVER2.Material m = f.Materials[i];
            string key = keys[i];
            int first = Array.FindIndex(keys, k =>
                string.Equals(k, key, StringComparison.OrdinalIgnoreCase));

            if (map.TryGetValue(key, out var e)
                || map.TryGetValue("n:" + (m.Name ?? ""), out e))
            {
                m.MTD = Resolve(e.Path, model);
                m.Index = first >= 0 ? first : i;
                m.GXIndex = e.GX >= 0 && e.GX < gxCount ? e.GX : 0;
                Console.WriteLine($"  [{i}] {key} -> {m.MTD} (matbin {m.Index}, gx {m.GXIndex})");
            }
            else
            {
                unmatched++;
                string raw = m.MTD ?? "";
                m.MTD = Resolve($"N:\\GR\\data\\Material\\mtd\\Chr\\{{CID}}\\{{CID}}_mat{i}.matxml", model);
                m.Index = first >= 0 ? first : i;
                m.GXIndex = 0;
                Console.Error.WriteLine($"  brak wpisu: [{i}] name='{m.Name}' key='{key}' raw='{raw}'");
            }
        }
        if (unmatched > 0)
            Console.Error.WriteLine($"UWAGA: {unmatched} materiałów bez wpisu w matmap.csv — użyto ścieżek zastępczych");

        // --- dummies: hash z faktycznej kości-rodzica ---
        int rehashed = 0;
        foreach (var d in f.Dummies)
        {
            if (d.ParentBoneIndex >= 0 && d.ParentBoneIndex < f.Nodes.Count)
            {
                uint h = Crc32(f.Nodes[d.ParentBoneIndex].Name);
                if (d.NameHash != h)
                {
                    d.NameHash = (int)h;
                    rehashed++;
                }
            }
        }
        Console.WriteLine($"dummies: przeliczono {rehashed} hashy z ParentBoneIndex");

        // --- SkeletonSet ---
        BuildSkeletons(f);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        f.Write(outPath);

        int disabled = f.Nodes.Count(n => n.Flags == FLVER.Node.NodeFlags.Disabled);
        Console.WriteLine($"zapisano: {outPath}");
        Console.WriteLine($"  węzły={f.Nodes.Count} (Disabled={disabled}) siatki={f.Meshes.Count} " +
                          $"materiały={f.Materials.Count} dummies={f.Dummies.Count} GXLists={f.GXLists.Count}");

        Console.WriteLine("weryfikacja round-trip:");
        bool ok = Verify(outPath, f.Nodes.Count, disabled);
        return ok ? 0 : 1;
    }

    private static void Usage()
    {
        Console.Error.WriteLine("FlverConv <in.flver> <out.flver> <matmap.csv> [--model 9010] [--bones-map plik.csv] [--dedupe]");
        Console.Error.WriteLine("FlverConv <in.flver> --dump-bones <plik.txt>");
    }

    // ---------- bones-map ----------

    private static void ApplyBoneMap(FLVER2 f, string mapPath, bool dedupe)
    {
        var entries = new List<(string Src, string Tgt)>();
        foreach (string raw in File.ReadAllLines(mapPath))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;
            string[] p = line.Split(';');
            if (p.Length < 2)
                continue;
            string s = p[0].Trim();
            string t = p[1].Trim();
            if (s.Length == 0 || t.Length == 0 || string.Equals(s, t, StringComparison.Ordinal))
                continue;
            entries.Add((s, t));
        }

        if (entries.Count == 0)
        {
            Console.Error.WriteLine($"UWAGA: {mapPath} nie zawiera żadnego wpisu");
            return;
        }

        var byName = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int i = 0; i < f.Nodes.Count; i++)
        {
            string n = f.Nodes[i].Name ?? "";
            if (!byName.TryGetValue(n, out var lst))
                byName[n] = lst = new List<int>(1);
            lst.Add(i);
        }

        var sources = new HashSet<string>(entries.Select(e => e.Src), StringComparer.Ordinal);
        var targets = new HashSet<string>(entries.Select(e => e.Tgt), StringComparer.Ordinal);

        int missing = 0, renamed = 0, collisions = 0;
        var renames = new List<(int Index, string Old, string New)>();

        foreach (var (src, tgt) in entries)
        {
            if (!byName.TryGetValue(src, out var idxs) || idxs.Count == 0)
            {
                missing++;
                Console.Error.WriteLine($"  bones-map: brak kości źródłowej '{src}' (docelowa '{tgt}')");
                continue;
            }

            if (idxs.Count > 1)
                Console.Error.WriteLine($"  bones-map: '{src}' występuje {idxs.Count}× — przemianowuję wszystkie");

            if (byName.TryGetValue(tgt, out var taken))
            {
                foreach (int t in taken)
                {
                    string tn = f.Nodes[t].Name ?? "";
                    if (sources.Contains(tn) && !string.Equals(tn, src, StringComparison.Ordinal))
                        continue;               // ta kość też zostanie przemianowana
                    if (string.Equals(tn, src, StringComparison.Ordinal))
                        continue;               // ta sama kość
                    collisions++;
                    Console.Error.WriteLine($"  bones-map: KOLIZJA '{src}' -> '{tgt}', nazwę trzyma już węzeł [{t}]");
                }
            }

            foreach (int idx in idxs)
            {
                string old = f.Nodes[idx].Name ?? "";
                f.Nodes[idx].Name = tgt;
                renames.Add((idx, old, tgt));
                renamed++;
            }
        }

        Console.WriteLine($"bones-map: {entries.Count} wpisów, przemianowano {renamed} kości, " +
                          $"brakujących {missing}, kolizji {collisions}");

        // duplikaty po zmianie
        var dupes = f.Nodes.Select((n, i) => new { Name = n.Name ?? "", i })
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .ToList();

        if (dupes.Count > 0)
        {
            Console.Error.WriteLine($"bones-map: {dupes.Count} zduplikowanych nazw po zmianie");
            foreach (var g in dupes)
                Console.Error.WriteLine($"  duplikat '{g.Key}' w węzłach: {string.Join(", ", g.Select(x => x.i))}");

            if (dedupe)
            {
                foreach (var g in dupes)
                {
                    int k = 1;
                    foreach (var x in g.Skip(1))
                    {
                        string nn = $"{g.Key}_{++k}";
                        while (f.Nodes.Any(n => string.Equals(n.Name, nn, StringComparison.Ordinal)))
                            nn = $"{g.Key}_{++k}";
                        Console.Error.WriteLine($"  --dedupe: [{x.i}] '{g.Key}' -> '{nn}'");
                        f.Nodes[x.i].Name = nn;
                    }
                }
            }
        }

        // sanity: czy cele w ogóle istnieją
        foreach (string t in targets)
            if (!f.Nodes.Any(n => string.Equals(n.Name, t, StringComparison.Ordinal)))
                Console.Error.WriteLine($"  bones-map: UWAGA cel '{t}' nie istnieje po zmianie");
    }

    private static void DumpBones(string inPath, string dumpPath)
    {
        FLVER2 f = FLVER2.Read(inPath);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dumpPath))!);

        var sb = new StringBuilder();
        sb.AppendLine("# idx;name;flags;parent");
        for (int i = 0; i < f.Nodes.Count; i++)
            sb.AppendLine($"{i};{f.Nodes[i].Name};{f.Nodes[i].Flags};{f.Nodes[i].ParentIndex}");
        File.WriteAllText(dumpPath, sb.ToString());

        var dupes = f.Nodes.Select((n, i) => new { Name = n.Name ?? "", i })
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .ToList();

        Console.WriteLine($"zrzut kości: {dumpPath} (węzły={f.Nodes.Count}, duplikaty={dupes.Count})");
        foreach (var g in dupes)
            Console.WriteLine($"  duplikat '{g.Key}' w węzłach: {string.Join(", ", g.Select(x => x.i))}");
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }

    private static uint Crc32(string s)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte b in Encoding.UTF8.GetBytes(s))
            c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    // ---------- reszta ----------

    private static string Resolve(string template, int model) => template
        .Replace("{CID}", $"c{model:D4}")
        .Replace("{CIDU}", $"C{model:D4}")
        .Replace("{ID}", $"{model:D4}");

    private static int ParseModel(string s)
    {
        string t = s.Trim().TrimStart('c', 'C');
        if (!int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
            || v <= 0 || v > 9999)
            throw new ArgumentException($"zły numer modelu: '{s}' (oczekiwano 1..9999 lub cXXXX)");
        return v;
    }

    private static string? GetOpt(string[] args, string key)
    {
        int i = Array.IndexOf(args, key);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static bool HasFlag(string[] args, string key) => Array.IndexOf(args, key) >= 0;

    private static bool Verify(string path, int expectedNodes, int expectedDisabled)
    {
        FLVER2 r = FLVER2.Read(path);
        bool ok = true;

        void Check(string label, bool cond)
        {
            Console.WriteLine($"  {(cond ? "OK  " : "FAIL")} {label}");
            if (!cond)
                ok = false;
        }

        Check($"węzły={r.Nodes.Count} (oczekiwano {expectedNodes})", r.Nodes.Count == expectedNodes);
        Check("0 węzłów z flagami 0", r.Nodes.All(n => n.Flags != 0));
        Check($"Disabled={r.Nodes.Count(n => n.Flags == FLVER.Node.NodeFlags.Disabled)} (oczekiwano {expectedDisabled})",
            r.Nodes.Count(n => n.Flags == FLVER.Node.NodeFlags.Disabled) == expectedDisabled);
        Check("SkeletonSet: BaseSkeleton == AllSkeletons == Nodes",
            r.Skeletons != null
            && r.Skeletons.BaseSkeleton.Count == r.Nodes.Count
            && r.Skeletons.AllSkeletons.Count == r.Nodes.Count);
        Check($"GXIndex w zakresie 0..{r.GXLists.Count - 1}",
            r.GXLists.Count > 0 && r.Materials.All(m => m.GXIndex >= 0 && m.GXIndex < r.GXLists.Count));
        Check("wszystkie MTD wskazują N:\\GR", r.Materials.All(m => m.MTD.Contains("\\GR\\")));
        Check("brak MTD z niepodstawionym tokenem",
            r.Materials.All(m => !m.MTD.Contains('{') && !m.MTD.Contains('}')));

        var dupes = r.Nodes.Select((n, i) => new { Name = n.Name ?? "", i })
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .ToList();
        Check($"brak zduplikowanych nazw kości ({dupes.Count})", dupes.Count == 0);
        foreach (var g in dupes)
            Console.WriteLine($"       duplikat '{g.Key}' w węzłach: {string.Join(", ", g.Select(x => x.i))}");

        var badHash = r.Dummies.Count(d =>
            d.ParentBoneIndex >= 0 && d.ParentBoneIndex < r.Nodes.Count
            && d.NameHash != Crc32(r.Nodes[d.ParentBoneIndex].Name));
        Check($"hashe dummy zgodne z nazwami kości (złych {badHash})", badHash == 0);

        return ok;
    }

    private static int FindDisabledBlockStart(FLVER2 f)
    {
        int i = f.Nodes.Count - 1;
        while (i >= 0 && f.Nodes[i].Flags.HasFlag(FLVER.Node.NodeFlags.Disabled))
            i--;
        return i + 1;
    }

    private static void BuildSkeletons(FLVER2 f)
    {
        var set = new FLVER2.SkeletonSet
        {
            BaseSkeleton = new List<FLVER2.SkeletonSet.Bone>(f.Nodes.Count),
            AllSkeletons = new List<FLVER2.SkeletonSet.Bone>(f.Nodes.Count),
        };

        for (int i = 0; i < f.Nodes.Count; i++)
        {
            FLVER.Node n = f.Nodes[i];

            set.BaseSkeleton.Add(new FLVER2.SkeletonSet.Bone(i)
            {
                ParentIndex = n.ParentIndex,
                FirstChildIndex = n.FirstChildIndex,
                NextSiblingIndex = n.NextSiblingIndex,
                PreviousSiblingIndex = n.PreviousSiblingIndex
            });

            set.AllSkeletons.Add(new FLVER2.SkeletonSet.Bone(i)
            {
                ParentIndex = n.ParentIndex,
                FirstChildIndex = n.FirstChildIndex,
                NextSiblingIndex = n.NextSiblingIndex,
                PreviousSiblingIndex = n.PreviousSiblingIndex
            });
        }

        f.Skeletons = set;
    }

    private static void FixShiftJisNames(FLVER2 f)
    {
        Encoding sj = Encoding.GetEncoding("shift_jis");

        string Fix(string? s)
        {
            if (string.IsNullOrEmpty(s))
                return s ?? "";
            if (!s.Any(c => c > 0xFF))
                return s.Trim('\0');

            var bytes = new byte[s.Length * 2];
            for (int i = 0; i < s.Length; i++)
            {
                bytes[2 * i] = (byte)(s[i] & 0xFF);
                bytes[(2 * i) + 1] = (byte)(s[i] >> 8);
            }
            string r = sj.GetString(bytes).Trim('\0');
            return r.Length == 0 ? s : r;
        }

        foreach (var n in f.Nodes)
            n.Name = Fix(n.Name);
        foreach (var m in f.Materials)
        {
            m.Name = Fix(m.Name);
            m.MTD = Fix(m.MTD);
        }
        foreach (var t in f.Materials.SelectMany(m => m.Textures))
        {
            t.Path = Fix(t.Path);
            t.ParamName = Fix(t.ParamName);
        }
    }

    private sealed record MapEntry(string Path, int GX);

    private static Dictionary<string, MapEntry> LoadMatMap(string path)
    {
        var d = new Dictionary<string, MapEntry>(StringComparer.OrdinalIgnoreCase);

        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path,
                "# DS3 MTD ; ER MATXML ; gxIndex\n" +
                "# tokeny: {CID} = cXXXX, {CIDU} = CXXXX, {ID} = XXXX\n" +
                "# kolumna z .mtd = klucz, kolumna z .matxml = ścieżka docelowa\n" +
                "C[ARSN].mtd;N:\\GR\\data\\Material\\mtd\\Chr\\{CID}\\{CID}_000.matxml;0\n");
            Console.Error.WriteLine($"brak {path} — utworzono szablon");
            return d;
        }

        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;

            string[] p = line.Split(';');
            if (p.Length < 3)
                continue;

            string? keyCol = p.FirstOrDefault(c => c.TrimEnd().EndsWith(".mtd", StringComparison.OrdinalIgnoreCase));
            string? pathCol = p.FirstOrDefault(c => c.TrimEnd().EndsWith(".matxml", StringComparison.OrdinalIgnoreCase));
            if (keyCol == null || pathCol == null)
                continue;

            int gx = 0;
            foreach (string c in p)
                if (!ReferenceEquals(c, keyCol) && !ReferenceEquals(c, pathCol)
                    && int.TryParse(c.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int g))
                {
                    gx = g;
                    break;
                }

            string key = Path.GetFileName(keyCol.Trim());
            if (key.Length > 0)
                d[key] = new MapEntry(pathCol.Trim(), gx);

            // dodatkowy klucz po nazwie materiału (pierwsza kolumna bez .mtd/.matxml i bez cyfr)
            foreach (string c in p)
            {
                string t = c.Trim();
                if (ReferenceEquals(c, keyCol) || ReferenceEquals(c, pathCol) || t.Length == 0)
                    continue;
                if (t.EndsWith(".mtd", StringComparison.OrdinalIgnoreCase)
                    || t.EndsWith(".matxml", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                    continue;
                d.TryAdd("n:" + t, new MapEntry(pathCol.Trim(), gx));
                break;
            }
        }

        if (d.Count == 0)
            Console.Error.WriteLine($"UWAGA: {path} nie zawiera żadnego wpisu");
        return d;
    }
}