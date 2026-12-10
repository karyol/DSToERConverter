using SoulsFormats;

internal static class AniBnd
{
    public static int Run(string[] argv)
    {
        var a = Args.Parse(argv);
        string src = a.Require("src");
        string outPath = a.Require("out");
        int dst = a.Int("dst-id");
        string? er = a.Get("er");
        int donorId = a.IntOrNull("donor") ?? 0;
        bool keepHkt = a.Has("keep-hkt");

        BND4 bnd;
        int fromId;
        bool donorMode = false;

        if (donorId > 0 && !string.IsNullOrWhiteSpace(er))
        {
            string dp = Path.Combine(er!, "chr", $"c{donorId:D4}.anibnd.dcx");
            if (!File.Exists(dp)) dp = Path.Combine(er!, "chr", $"c{donorId:D4}.anibnd");
            if (!File.Exists(dp)) throw new FileNotFoundException($"brak anibnd donora: {dp}");

            bnd = Util.Open(dp);
            fromId = donorId;
            donorMode = true;
            Console.WriteLine($"donor mode: {dp}");
        }
        else
        {
            if (!File.Exists(src)) throw new FileNotFoundException($"brak źródła: {src}");
            bnd = Util.Open(src);
            fromId = ParseId(src);
            Console.WriteLine("source-copy mode — DS3 skeleton, hkx not converted, animations will not play in ER");
        }

        Util.RenameId(bnd, fromId, dst);

        if (!keepHkt)
        {
            int removed = bnd.Files.RemoveAll(f =>
                f.Name.EndsWith(".hkt", StringComparison.OrdinalIgnoreCase) ||
                f.Name.EndsWith(".clm2", StringComparison.OrdinalIgnoreCase));
            if (removed > 0) Console.WriteLine($"removed {removed} hkt/clm2 files");
        }

        if (donorMode)
        {
            string? skel = FindSkeleton(bnd, er!, donorId);
            if (skel == null)
                throw new InvalidDataException("donor has no skeleton hkx (neither anibnd nor chrbnd)");
            Console.WriteLine($"donor skeleton: {skel} — FLVER must carry bones with the same names and order");
        }

        Util.Save(bnd, outPath);
        Console.WriteLine($"saved {outPath} ({bnd.Files.Count} files)");
        return 0;
    }

    // w ER szkielet lezy w chrbnd, nie w anibnd
    private static string? FindSkeleton(BND4 anibnd, string er, int donor)
    {
        var inAni = anibnd.Files.FirstOrDefault(f =>
            f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileNameWithoutExtension(f.Name)
                .StartsWith($"c{donor:D4}", StringComparison.OrdinalIgnoreCase));
        if (inAni != null)
            return inAni.Name;

        foreach (string name in new[] { $"c{donor:D4}.chrbnd.dcx", $"c{donor:D4}.chrbnd" })
        {
            string p = Path.Combine(er, "chr", name);
            if (!File.Exists(p))
                continue;

            try
            {
                var cb = Util.Open(p);
                var hit = cb.Files.FirstOrDefault(f =>
                    Path.GetFileName(f.Name.Replace('\\', '/'))
                        .Equals($"c{donor:D4}.hkx", StringComparison.OrdinalIgnoreCase));
                if (hit != null)
                    return $"chrbnd:{hit.Name}";
            }
            catch (Exception e)
            {
                Console.WriteLine($"  cannot open {p}: {e.Message}");
            }
        }

        return null;
    }

    private static int ParseId(string path)
    {
        string n = Path.GetFileName(path);
        if (n.Length >= 5 && n[0] == 'c' && int.TryParse(n.AsSpan(1, 4), out int id)) return id;
        throw new ArgumentException($"nie da się odczytać ID z {n}");
    }
}