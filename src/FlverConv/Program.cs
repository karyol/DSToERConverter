// FlverConv — konwersja FLVER 0x20014 (DS3) -> 0x2001A (ER)
// Użycie: FlverConv <in.flver> <out.flver> <matmap.csv> [--model 9010] [--audit raport.txt]
//         [--no-hash] [--rename-dummies] [--attach-orphans|--attach-master]
//         [--rebuild-links] [--dump-mats] [--bones-map data/bones/c5140-c2130.csv]
using SoulsFormats;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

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
        if (args.Length < 3)
        {
            Console.Error.WriteLine(
                "FlverConv <in.flver> <out.flver> <matmap.csv> [--model 9010] [--audit raport.txt] " +
                "[--no-hash] [--rename-dummies] [--attach-orphans|--attach-master] " +
                "[--rebuild-links] [--dump-mats] [--bones-map mapa.csv]");
            return 2;
        }

        string inPath = args[0];
        string outPath = args[1];
        string mapPath = args[2];

        if (!File.Exists(inPath))
        {
            Console.Error.WriteLine($"brak pliku wejściowego: {inPath}");
            return 2;
        }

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

        string? auditPath = GetOpt(args, "--audit");
        string? bonesPath = GetOpt(args, "--bones-map");
        bool hashDummies = !args.Contains("--no-hash");
        bool renameDummies = args.Contains("--rename-dummies");
        bool attachOrphans = args.Contains("--attach-orphans");
        bool attachMaster = args.Contains("--attach-master");
        bool rebuildLinks = args.Contains("--rebuild-links") || attachOrphans || attachMaster;
        bool dumpMats = args.Contains("--dump-mats");

        FLVER2 f = FLVER2.Read(inPath);
        if (f.Header.Version != SrcVersion)
            Console.Error.WriteLine($"uwaga: wersja {f.Header.Version:X}, oczekiwano {SrcVersion:X}");

        Console.WriteLine($"model docelowy: c{model:D4}");
        Console.WriteLine($"tryb stringów wejścia: Unicode={f.Header.Unicode}");

        if (f.Nodes.Count > short.MaxValue)
        {
            Console.Error.WriteLine(
                $"błąd: {f.Nodes.Count} węzłów przekracza zakres short ({short.MaxValue})");
            return 3;
        }

        int repaired = NormalizeNames(f);
        if (repaired > 0)
            Console.WriteLine($"naprawiono nazw z UTF-16-bajtów: {repaired}");

        // źródłowe MTD i DummyOwner do audytu / zachowania (przed nadpisaniem)
        var srcMtd = f.Materials.Select(m => m.MTD ?? "").ToArray();
        var srcOwners = new HashSet<int>(Enumerable.Range(0, f.Nodes.Count)
            .Where(i => f.Nodes[i].Flags.HasFlag(FLVER.Node.NodeFlags.DummyOwner)));

        f.Header.Version = DstVersion;
        f.Header.Unicode = true;
        f.Header.BigEndian = false;

        var map = LoadMatMap(mapPath);

        var meshNodes = new HashSet<int>(f.Meshes.Select(m => m.NodeIndex));

        // DummyOwner: rodzic OR attach-target — wariant permisywny z docs/FLAGS.md.
        // Używane TYLKO przy flagach; rename ma własny, węższy filtr.
        var dummyParents = new HashSet<int>(f.Dummies
            .SelectMany(d => new[] { (int)d.ParentBoneIndex, (int)d.AttachBoneIndex })
            .Where(i => i >= 0));

        // block Disabled wyznaczamy na oryginalnych flagach, zanim cokolwiek zmienimy
        int disabledFirst = FindDisabledBlockStart(f);

        // kolejność jest istotna:
        // 1) podpięcie osieroconych musi widzieć ORYGINALNE nazwy (hood/fga/オブジェクト),
        // 2) rename musi objąć nazwy-śmieci, zanim trafią do mapy kości,
        // 3) mapa kości pracuje na nazwach donorowych,
        // 4) na końcu twardo rozbrajamy kolizje.
        if (attachOrphans)
        {
            int moved = AttachOrphans(f);
            Console.WriteLine($"podpięto osieroconych węzłów: {moved}");
        }
        else if (attachMaster)
        {
            int moved = AttachMaster(f);
            Console.WriteLine($"podpięto osieroconych węzłów (master): {moved}");
        }

        if (renameDummies)
        {
            int renamed = RenameDummyNodes(f);
            Console.WriteLine($"przemianowano węzłów dummy: {renamed}");
        }

        if (bonesPath != null)
        {
            try
            {
                ApplyBoneMap(f, bonesPath);
            }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                Console.Error.WriteLine(e.Message);
                return 2;
            }
        }

        int disambiguated = DisambiguateNodeNames(f);
        if (disambiguated > 0)
            Console.WriteLine($"rozbitych kolizji nazw: {disambiguated}");

        if (rebuildLinks)
            RebuildLinks(f);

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
            bool branching = f.Nodes.Any(o => o.ParentIndex == i);

            if (meshNodes.Contains(i))
            {
                n.Flags = FLVER.Node.NodeFlags.Mesh;
                if (srcOwners.Contains(i) || (!leafByName && branching))
                    n.Flags |= FLVER.Node.NodeFlags.DummyOwner;
                continue;
            }

            n.Flags = FLVER.Node.NodeFlags.Bone;
            if (srcOwners.Contains(i) || (!leafByName && (branching || dummyParents.Contains(i))))
                n.Flags |= FLVER.Node.NodeFlags.DummyOwner;
        }

        // --- GX ---
        f.GXLists.Clear();
        int gxCount = 1;
        foreach (var e in map.Entries)
            if (e.GX + 1 > gxCount)
                gxCount = e.GX + 1;
        for (int i = 0; i < gxCount; i++)
            f.GXLists.Add(new FLVER2.GXList());

        // --- materiały ---
        if (dumpMats)
        {
            Console.WriteLine("materiały źródłowe:");
            for (int i = 0; i < f.Materials.Count; i++)
                Console.WriteLine($"  [{i}] name='{f.Materials[i].Name}' mtd='{srcMtd[i]}'");
        }

        string[] keys = f.Materials.Select((m, i) => Path.GetFileName(srcMtd[i])).ToArray();

        // przejście 1: rozwiąż MTD. nazwa materiału ma pierwszeństwo,
        // MTD jest tylko fallbackiem, bo mat0 i mat5 dzielą ten sam klucz
        var resolved = new string[f.Materials.Count];
        var wantedGx = new int[f.Materials.Count];
        int unmatched = 0;

        for (int i = 0; i < f.Materials.Count; i++)
        {
            FLVER2.Material m = f.Materials[i];
            MapEntry? hit = null;
            string via = "";

            if (map.TryMatchName(m.Name ?? "", out MapEntry byName))
            {
                hit = byName;
                via = "nazwa";
            }
            else if (map.TryMatchMtd(keys[i], out MapEntry byMtd))
            {
                hit = byMtd;
                via = "mtd";
            }

            if (hit != null)
            {
                string raw = Resolve(hit.Path, model);
                resolved[i] = NormalizeMtd(raw, out bool changed);
                if (changed)
                    Console.WriteLine($"  [{i}] ścieżka poprawiona: {raw} -> {resolved[i]}");
                wantedGx[i] = hit.GX;
                Console.WriteLine($"  [{i}] {via}:{m.Name} -> {resolved[i]} (gx {hit.GX})");
            }
            else
            {
                unmatched++;
                resolved[i] = Resolve(
                    "N:\\GR\\data\\Material\\mtd\\Chr\\{CID}\\{CID}_mat" + i + ".matxml", model);
                wantedGx[i] = 0;
                Console.Error.WriteLine($"  brak wpisu: [{i}] name='{m.Name}' mtd='{resolved[i]}' key='{keys[i]}'");
            }
        }

        // przejście 2: matbin dzielimy tylko przy identycznej ścieżce MTD,
        // nie przy samym kluczu źródłowym — inaczej różne MTD trafiają na jeden matbin
        for (int i = 0; i < f.Materials.Count; i++)
        {
            int first = Array.FindIndex(resolved, r =>
                string.Equals(r, resolved[i], StringComparison.OrdinalIgnoreCase));

            f.Materials[i].MTD = resolved[i];
            f.Materials[i].Index = first >= 0 ? first : i;
            f.Materials[i].GXIndex = wantedGx[i] >= 0 && wantedGx[i] < gxCount ? wantedGx[i] : 0;
            Console.WriteLine($"  [{i}] matbin {f.Materials[i].Index}, gx {f.Materials[i].GXIndex}");
        }

        if (unmatched > 0)
            Console.Error.WriteLine(
                $"UWAGA: {unmatched} materiałów bez wpisu w matmap.csv — użyto ścieżek zastępczych");

        // --- dummies: hash z nazwy rodzica + ReferenceID ---
        // MUSI być po wszystkich zmianach nazw, inaczej hashe rozjadą się z Verify.
        if (hashDummies)
            HashDummies(f);

        // --- SkeletonSet ---
        BuildSkeletons(f);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        f.Write(outPath);

        int disabled = f.Nodes.Count(n => n.Flags == FLVER.Node.NodeFlags.Disabled);
        Console.WriteLine($"zapisano: {outPath}");
        Console.WriteLine($"  węzły={f.Nodes.Count} (Disabled={disabled}) siatki={f.Meshes.Count} " +
                          $"materiały={f.Materials.Count} dummies={f.Dummies.Count} GXLists={f.GXLists.Count}");

        if (auditPath != null)
        {
            WriteAudit(auditPath, f, srcMtd);
            Console.WriteLine($"audit: {auditPath}");
        }

        Console.WriteLine("weryfikacja round-trip:");
        bool ok = Verify(outPath, f.Nodes.Count, disabled, f.Dummies.Count, hashDummies);
        return ok ? 0 : 1;
    }

    private static short S(int v)
    {
        if (v < short.MinValue || v > short.MaxValue)
            throw new InvalidOperationException($"indeks {v} nie mieści się w short");
        return (short)v;
    }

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

    // C[cc9010]_body.matxml -> c9010_body.matxml ; zachowuje katalog i rozszerzenie.
    private static string NormalizeMtd(string path, out bool changed)
    {
        changed = false;
        string dir = Path.GetDirectoryName(path) ?? "";
        string file = Path.GetFileName(path);
        string ext = Path.GetExtension(file);
        string stem = Path.GetFileNameWithoutExtension(file);

        string norm = stem.Replace("[", "").Replace("]", "");
        Match m = Regex.Match(norm, @"^[Cc]+(\d{1,4})(_.*)?$");
        if (m.Success)
        {
            string candidate = "c" + m.Groups[1].Value + (m.Groups[2].Success ? m.Groups[2].Value : "");
            string rebuilt = Path.Combine(dir, candidate + ext);
            if (!string.Equals(rebuilt, path, StringComparison.Ordinal))
            {
                changed = true;
                return rebuilt;
            }
        }
        return path;
    }

    private static bool Verify(string path, int expectedNodes, int expectedDisabled,
                               int expectedDummies, bool checkHashes)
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
        Check($"dummies={r.Dummies.Count} (oczekiwano {expectedDummies})", r.Dummies.Count == expectedDummies);
        Check("SkeletonSet: BaseSkeleton == AllSkeletons == Nodes",
            r.Skeletons != null
            && r.Skeletons.BaseSkeleton.Count == r.Nodes.Count
            && r.Skeletons.AllSkeletons.Count == r.Nodes.Count);
        Check($"GXIndex w zakresie 0..{r.GXLists.Count - 1}",
            r.GXLists.Count > 0 && r.Materials.All(m => m.GXIndex >= 0 && m.GXIndex < r.GXLists.Count));
        Check("wszystkie MTD wskazują N:\\GR", r.Materials.All(m => m.MTD.Contains("\\GR\\")));
        Check("brak MTD z niepodstawionym tokenem",
            r.Materials.All(m => !m.MTD.Contains('{') && !m.MTD.Contains('}')));
        Check("materiały o tym samym matbinie mają identyczne MTD",
            r.Materials.GroupBy(m => m.Index).All(g =>
                g.Select(m => m.MTD).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1));

        var dupes = r.Nodes.Select((n, i) => (n.Name, i))
            .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key} [{string.Join("/", g.Select(t => t.i))}]")
            .ToList();
        Check($"brak zduplikowanych nazw kości ({dupes.Count}" +
              (dupes.Count > 0 ? ": " + string.Join(", ", dupes) : "") + ")", dupes.Count == 0);

        if (checkHashes)
        {
            var bad = new List<int>();
            for (int i = 0; i < r.Dummies.Count; i++)
                if (r.Dummies[i].NameHash != DummyHash(r, r.Dummies[i]))
                    bad.Add(i);
            Check($"hashe dummy zgodne z nazwami kości (złych {bad.Count}" +
                  (bad.Count > 0 ? ": " + string.Join(", ", bad.Take(12)) : "") + ")", bad.Count == 0);
        }

        return ok;
    }

    private static int FindDisabledBlockStart(FLVER2 f)
    {
        int i = f.Nodes.Count - 1;
        while (i >= 0 && f.Nodes[i].Flags.HasFlag(FLVER.Node.NodeFlags.Disabled))
            i--;
        return i + 1;
    }

    private static int AttachOrphans(FLVER2 f)
    {
        int head = f.Nodes.FindIndex(n => n.Name.Equals("Head", StringComparison.OrdinalIgnoreCase));
        int spine2 = f.Nodes.FindIndex(n => n.Name.Equals("Spine2", StringComparison.OrdinalIgnoreCase));
        int pelvis = f.Nodes.FindIndex(n => n.Name.Equals("Pelvis", StringComparison.OrdinalIgnoreCase));
        const int master = 0;
        int changed = 0;

        for (int i = 1; i < f.Nodes.Count; i++)
        {
            FLVER.Node n = f.Nodes[i];
            if (n.ParentIndex >= 0 || n.Flags.HasFlag(FLVER.Node.NodeFlags.Disabled))
                continue;

            int p;
            if (n.Flags.HasFlag(FLVER.Node.NodeFlags.Mesh))
                p = master;
            else if (n.Name.Contains("hood", StringComparison.OrdinalIgnoreCase))
                p = head >= 0 ? head : master;
            else if (n.Name.StartsWith("fga", StringComparison.OrdinalIgnoreCase)
                     || n.Name.StartsWith("オブジェクト", StringComparison.Ordinal))
                p = spine2 >= 0 ? spine2 : (pelvis >= 0 ? pelvis : master);
            else
                p = master;

            n.ParentIndex = S(p);
            changed++;
            Console.WriteLine($"  podpięto [{i}] '{n.Name}' -> [{p}]");
        }

        return changed;
    }

    // Wariant --attach-master: każdy osierocony węzeł na Master (0), bez heurystyk.
    private static int AttachMaster(FLVER2 f)
    {
        int changed = 0;

        for (int i = 1; i < f.Nodes.Count; i++)
        {
            FLVER.Node n = f.Nodes[i];
            if (n.ParentIndex >= 0 || n.Flags.HasFlag(FLVER.Node.NodeFlags.Disabled))
                continue;

            n.ParentIndex = 0;
            changed++;
            Console.WriteLine($"  podpięto (master) [{i}] '{n.Name}' -> [0]");
        }

        return changed;
    }

    // Rename obejmuje każdy węzeł z nazwą, która jest nie do przyjęcia:
    // Dummy*, znaki spoza ASCII, '?' albo duplikat. Czyste nazwy kości
    // (Head, Spine2, weapon1, Body_Model...) zostają nietknięte.
    // UWAGA: attach-target NIE wystarcza — prawie każda kość jest czyimś
    // attach-targetem i rename zjadłby cały szkielet.
    private static int RenameDummyNodes(FLVER2 f)
    {
        var dupNames = f.Nodes
            .GroupBy(n => n.Name ?? "", StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        int n = 0;
        for (int idx = 0; idx < f.Nodes.Count; idx++)
        {
            FLVER.Node node = f.Nodes[idx];
            string name = node.Name ?? "";

            bool dummyLike = name.StartsWith("Dummy", StringComparison.OrdinalIgnoreCase);
            bool garbage = name.Any(c => c > 0x7F || c == '?');
            bool duplicate = dupNames.Contains(name);

            if (!dummyLike && !garbage && !duplicate)
                continue;

            string old = node.Name;
            node.Name = $"Dummy_r{n++:D2}";
            Console.WriteLine($"  rename [{idx}] {old} -> {node.Name}");
        }

        return n;
    }

    // Rozbija kolizje nazw po mapowaniu. Węzeł żywy (bez Disabled) zachowuje
    // nazwę kanoniczną, pozostałe dostają sufiks z indeksem. Powtarza, aż
    // nazwy będą unikalne co do znaku.
    private static int DisambiguateNodeNames(FLVER2 f)
    {
        int changed = 0;

        for (int pass = 0; pass < 5; pass++)
        {
            var groups = f.Nodes.Select((n, i) => (n, i))
                .GroupBy(t => t.n.Name ?? "", StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .ToList();

            if (groups.Count == 0)
                break;

            foreach (var g in groups)
            {
                var ordered = g
                    .OrderBy(t => t.n.Flags.HasFlag(FLVER.Node.NodeFlags.Disabled) ? 1 : 0)
                    .ThenBy(t => t.i)
                    .ToList();

                for (int k = 1; k < ordered.Count; k++)
                {
                    (FLVER.Node node, int idx) = ordered[k];
                    node.Name = $"{node.Name}_{idx}";
                    changed++;
                    Console.WriteLine($"  kolizja nazw: [{idx}] '{g.Key}' -> '{node.Name}'");
                }
            }
        }

        return changed;
    }

    private static void RebuildLinks(FLVER2 f)
    {
        for (int i = 0; i < f.Nodes.Count; i++)
        {
            f.Nodes[i].FirstChildIndex = -1;
            f.Nodes[i].NextSiblingIndex = -1;
            f.Nodes[i].PreviousSiblingIndex = -1;
        }

        var children = Enumerable.Range(0, f.Nodes.Count)
            .GroupBy(i => (int)f.Nodes[i].ParentIndex)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x).ToList());

        foreach (var kv in children)
        {
            if (kv.Key < 0 || kv.Key >= f.Nodes.Count)
                continue;

            List<int> list = kv.Value;
            f.Nodes[kv.Key].FirstChildIndex = S(list[0]);
            for (int k = 0; k < list.Count; k++)
            {
                f.Nodes[list[k]].PreviousSiblingIndex = k > 0 ? S(list[k - 1]) : (short)-1;
                f.Nodes[list[k]].NextSiblingIndex = k + 1 < list.Count ? S(list[k + 1]) : (short)-1;
            }
        }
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

    // Przemianowanie kości na nazwy donora. Indeksy i wagi siatek zostają.
    private static void ApplyBoneMap(FLVER2 f, string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"brak pliku mapy kości: {path}", path);

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;

            string[] p = line.Split(';');
            if (p.Length < 2)
                continue;

            string src = p[0].Trim();
            string dst = p[1].Trim();
            if (src.Length == 0 || dst.Length == 0)
                continue;

            map[src] = dst;
        }

        if (map.Count == 0)
            throw new InvalidDataException($"pusta mapa kości: {path}");

        var present = new HashSet<string>(f.Nodes.Select(n => n.Name), StringComparer.OrdinalIgnoreCase);
        var hashBefore = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in map)
            if (present.Contains(kv.Key))
                hashBefore[kv.Key] = Crc32(kv.Key);

        int renamed = 0;
        for (int i = 0; i < f.Nodes.Count; i++)
        {
            FLVER.Node n = f.Nodes[i];
            string name = n.Name ?? "";
            if (!map.TryGetValue(name, out string? dst) || dst == null)
                continue;
            if (string.Equals(name, dst, StringComparison.Ordinal))
                continue;

            Console.WriteLine($"  kość [{i}] {name} -> {dst}");
            n.Name = dst;
            renamed++;
        }

        // dummies trzymają CRC32 nazwy kości — przemianowanie musi je zaktualizować
        int rehashed = 0;
        foreach (FLVER.Dummy d in f.Dummies)
        {
            if (d.NameHash == 0)
                continue;

            uint h = unchecked((uint)d.NameHash);
            foreach (var kv in hashBefore)
            {
                if (Crc32(kv.Key) != h)
                    continue;
                d.NameHash = unchecked((int)Crc32(map[kv.Key]));
                rehashed++;
                break;
            }
        }

        foreach (var kv in map)
            if (!present.Contains(kv.Key))
                Console.Error.WriteLine(
                    $"  bones-map: brak kości źródłowej '{kv.Key}' (docelowa '{kv.Value}')");

        Console.WriteLine(
            $"bones-map: {map.Count} wpisów, przemianowano {renamed} kości, {rehashed} dummy hash");
    }

    private static string DummyParentName(FLVER2 f, FLVER.Dummy d) =>
        d.ParentBoneIndex >= 0 && d.ParentBoneIndex < f.Nodes.Count
            ? f.Nodes[d.ParentBoneIndex].Name
            : "root";

    // Jedno źródło prawdy dla hashy: HashDummies i Verify liczą tym samym kodem.
    private static int DummyHash(FLVER2 f, FLVER.Dummy d)
    {
        uint h = Crc32($"{DummyParentName(f, d)}_{d.ReferenceID}");
        return h == 0 ? 1 : unchecked((int)h);
    }

    private static void HashDummies(FLVER2 f)
    {
        foreach (FLVER.Dummy d in f.Dummies)
            d.NameHash = DummyHash(f, d);
    }

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    private static uint[] BuildCrc32Table()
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
            c = Crc32Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    // Nagłówek może kłamać o Unicode. Reassemblujemy bajty tylko wtedy, gdy string
    // rzeczywiście przyszedł z odczytu UTF-16 (czyli zawiera znaki spoza 0xFF).
    private static int NormalizeNames(FLVER2 f)
    {
        Encoding sj = Encoding.GetEncoding("shift_jis");
        int repaired = 0;

        string Fix(string? s, out bool did)
        {
            did = false;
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
            if (r.Length == 0)
                return s;

            did = true;
            return r;
        }

        for (int i = 0; i < f.Nodes.Count; i++)
        {
            string v = Fix(f.Nodes[i].Name, out bool d);
            f.Nodes[i].Name = v;
            if (d) repaired++;
        }
        for (int i = 0; i < f.Materials.Count; i++)
        {
            f.Materials[i].Name = Fix(f.Materials[i].Name, out _);
            f.Materials[i].MTD = Fix(f.Materials[i].MTD, out _);
        }
        foreach (var t in f.Materials.SelectMany(m => m.Textures))
        {
            t.Path = Fix(t.Path, out _);
            t.ParamName = Fix(t.ParamName, out _);
        }

        return repaired;
    }

    private sealed record MapEntry(string Path, int GX);

    private sealed class MapFile
    {
        private readonly Dictionary<string, MapEntry> _byName = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MapEntry> _byMtd = new(StringComparer.OrdinalIgnoreCase);

        public IEnumerable<MapEntry> Entries => _byName.Values.Concat(_byMtd.Values);

        public static string Norm(string s) =>
            s.Trim().ToLowerInvariant().Replace("[", "").Replace("]", "").Replace(" ", "");

        // "C[ARSN].mtd" rozwija się na formę bez nawiasów ORAZ na CA/CR/CS/CN
        private static IEnumerable<string> Variants(string key)
        {
            var results = new List<string> { Norm(key) };
            var queue = new Queue<string>();
            queue.Enqueue(key);

            while (queue.Count > 0)
            {
                string cur = queue.Dequeue();
                int open = cur.IndexOf('[');
                int close = open >= 0 ? cur.IndexOf(']', open) : -1;
                if (open < 0 || close < 0)
                    continue;

                string prefix = cur[..open];
                string suffix = cur[(close + 1)..];
                for (int k = open + 1; k < close; k++)
                {
                    string v = prefix + cur[k] + suffix;
                    results.Add(Norm(v));
                    queue.Enqueue(v);
                }
            }

            return results;
        }

        public void AddName(string key, MapEntry e)
        {
            foreach (string v in Variants(key))
                _byName[v] = e;
        }

        public void AddMtd(string key, MapEntry e)
        {
            foreach (string v in Variants(key))
                _byMtd[v] = e;
        }

        public bool TryMatchName(string key, out MapEntry entry) => Match(_byName, key, out entry);

        public bool TryMatchMtd(string key, out MapEntry entry) => Match(_byMtd, key, out entry);

        private static bool Match(Dictionary<string, MapEntry> dict, string key, out MapEntry entry)
        {
            string n = Norm(key);

            if (dict.TryGetValue(n, out MapEntry? found) && found != null)
            {
                entry = found;
                return true;
            }

            foreach (var kv in dict)
            {
                if (kv.Key.IndexOfAny(new[] { '*', '?' }) < 0)
                    continue;

                string pattern = "^" + Regex.Escape(kv.Key)
                    .Replace("\\*", ".*").Replace("\\?", ".") + "$";

                if (Regex.IsMatch(n, pattern))
                {
                    entry = kv.Value;
                    return true;
                }
            }

            entry = null!;
            return false;
        }
    }

    private static MapFile LoadMatMap(string path)
    {
        var m = new MapFile();

        if (!File.Exists(path))
        {
            File.WriteAllText(path,
                "# nazwa materiału ; DS3 MTD ; ER MATXML ; [gxIndex, domyślnie 0] ; [donor]\n" +
                "# tokeny: {CID} = cXXXX, {CIDU} = CXXXX, {ID} = XXXX\n" +
                "# kolumna 0 = nazwa materiału (albo klucz MTD, gdy kończy się na .mtd)\n" +
                "05 - Default;C[ARSN].mtd;N:\\GR\\data\\Material\\mtd\\Chr\\matxml\\C[{CID}]_fabric.matxml;0;fabric\n");
            Console.Error.WriteLine($"brak {path} — utworzono szablon");
            return m;
        }

        int skipped = 0;

        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.TrimStart('\uFEFF').Trim();
            if (line.Length == 0)
                continue;

            // komentarz to linia z '#' i BEZ ścieżki — nazwy typu "#00# wings"
            // też zaczynają się od '#' i muszą przetrwać
            bool hasPath = line.Contains(".matxml", StringComparison.OrdinalIgnoreCase)
                           || line.Contains('\\');
            if (line[0] == '#' && !hasPath)
                continue;

            string[] p = line.Split(';');

            // kolumna docelowa to ta ze ścieżką — reszta to klucze i aliasy
            int pathIdx = -1;
            for (int k = 1; k < p.Length; k++)
            {
                string c = p[k].Trim();
                if (c.Contains('\\') || c.EndsWith(".matxml", StringComparison.OrdinalIgnoreCase))
                {
                    pathIdx = k;
                    break;
                }
            }

            if (pathIdx < 0)
            {
                skipped++;
                continue;
            }

            // gx: pierwsza kolumna liczbowa ZA ścieżką; dalsze kolumny (donor) ignorujemy
            int gx = 0;
            for (int k = pathIdx + 1; k < p.Length; k++)
            {
                if (int.TryParse(p[k].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedGx))
                {
                    gx = parsedGx;
                    break;
                }
            }

            string target = p[pathIdx].Trim();
            string key = p[0].Trim();
            if (key.Length == 0 || target.Length == 0)
            {
                skipped++;
                continue;
            }

            var e = new MapEntry(target, gx);

            // kolumna 0: klucz MTD, gdy wygląda jak plik MTD, inaczej nazwa materiału
            if (key.StartsWith("n:", StringComparison.OrdinalIgnoreCase))
                m.AddName(key[2..].Trim(), e);
            else if (key.EndsWith(".mtd", StringComparison.OrdinalIgnoreCase))
                m.AddMtd(Path.GetFileName(key), e);
            else
                m.AddName(key, e);

            // pozostałe kolumny przed ścieżką to aliasy MTD
            for (int k = 1; k < pathIdx; k++)
            {
                string alias = p[k].Trim();
                if (alias.EndsWith(".mtd", StringComparison.OrdinalIgnoreCase))
                    m.AddMtd(Path.GetFileName(alias), e);
            }
        }

        int count = m.Entries.Count();
        Console.WriteLine($"matmap: {count} wpisów" +
                          (skipped > 0 ? $", pominięto {skipped} linii" : ""));

        if (count == 0)
            Console.Error.WriteLine($"UWAGA: {path} nie dał żadnego wpisu — wszystkie materiały pójdą na ścieżki zastępcze");

        return m;
    }

    private static void WriteAudit(string path, FLVER2 f, string[] srcMtd)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"węzły: {f.Nodes.Count}");
        sb.AppendLine();

        for (int i = 0; i < f.Nodes.Count; i++)
        {
            FLVER.Node n = f.Nodes[i];
            sb.AppendLine($"[{i,3}] flags={(int)n.Flags,-5} ({n.Flags}) parent={n.ParentIndex} " +
                          $"child={n.FirstChildIndex} next={n.NextSiblingIndex} " +
                          $"prev={n.PreviousSiblingIndex}  {n.Name}");
        }

        sb.AppendLine();
        sb.AppendLine("materiały:");
        for (int i = 0; i < f.Materials.Count; i++)
        {
            FLVER2.Material m = f.Materials[i];
            sb.AppendLine($"[{i}] name='{m.Name}' src='{srcMtd[i]}' out='{m.MTD}' " +
                          $"matbin={m.Index} gx={m.GXIndex}");
        }

        sb.AppendLine();
        sb.AppendLine("dummies:");
        for (int i = 0; i < f.Dummies.Count; i++)
        {
            FLVER.Dummy d = f.Dummies[i];
            sb.AppendLine($"[{i,3}] refID={d.ReferenceID} parent={d.ParentBoneIndex} " +
                          $"attach={d.AttachBoneIndex} hash=0x{d.NameHash:X8} " +
                          $"oczekiwany=0x{DummyHash(f, d):X8}");
        }

        var dupes = f.Nodes.GroupBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        sb.AppendLine();
        sb.AppendLine($"zduplikowane nazwy: {dupes.Count}" +
                      (dupes.Count > 0 ? " -> " + string.Join(", ", dupes) : ""));

        var orphans = f.Nodes.Select((n, i) => (n, i))
            .Where(t => t.n.ParentIndex < 0
                        && !t.n.Flags.HasFlag(FLVER.Node.NodeFlags.Disabled)
                        && t.i != 0)
            .Select(t => t.i).ToList();
        sb.AppendLine($"osierocone węzły (parent -1): {orphans.Count}" +
                      (orphans.Count > 0 ? " -> " + string.Join(", ", orphans) : ""));

        var gxHist = f.Materials.GroupBy(m => m.GXIndex)
            .OrderBy(g => g.Key).Select(g => $"gx{g.Key}={g.Count()}");
        sb.AppendLine($"rozkład gx: {string.Join(", ", gxHist)}");

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }
}