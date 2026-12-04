using SoulsFormats;

internal static class TpfList
{
    public static int Run(string[] argv)
    {
        var a = Args.Parse(argv);
        string path = a.Require("tpf");
        string? filter = a.Get("filter");

        var tpf = TPF.Read(path);
        var names = tpf.Textures
            .Select(t => Path.GetFileName(t.Name.Replace('\\', '/')))
            .Where(n => filter == null || n.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Console.WriteLine($"{Path.GetFileName(path)}: {tpf.Textures.Count} entries, {names.Count} matching");
        foreach (string n in names.Take(300))
            Console.WriteLine($"  {n}");
        return 0;
    }
}