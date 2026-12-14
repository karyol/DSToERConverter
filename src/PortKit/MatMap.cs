using System.Text.RegularExpressions;

internal sealed class MatMap
{
    internal sealed record Row(string Er, int Gx, string? Donor);

    private readonly Dictionary<string, Row> _mtd = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Row> _name = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(Regex Rx, Row Row)> _mtdRx = new();
    private readonly List<(Regex Rx, Row Row)> _nameRx = new();

    // DS3 trzyma w MTD literalne nawiasy (C[ARSN].mtd) - normalizujemy po obu stronach.
    private static string Norm(string s) => s.Replace("[", "").Replace("]", "");

    // Format: klucz ; [mtd-alias...] ; ER MATXML ; [gx] ; [donor]
    // Kolumna ze ścieżką rozpoznawana po treści, gx to pierwsza liczba za nią.
    public static MatMap Load(string path)
    {
        var map = new MatMap();
        int loaded = 0;

        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.TrimStart('\uFEFF').Trim();
            if (line.Length == 0)
                continue;

            bool hasPath = line.Contains(".matxml", StringComparison.OrdinalIgnoreCase)
                           || line.Contains('\\');
            if (line[0] == '#' && !hasPath)
                continue;

            string[] p = line.Split(';');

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
                continue;

            int gx = 0;
            string? donor = null;
            for (int k = pathIdx + 1; k < p.Length; k++)
            {
                string c = p[k].Trim();
                if (c.Length == 0)
                    continue;
                if (donor == null && int.TryParse(c, out int parsedGx))
                {
                    gx = parsedGx;
                    continue;
                }
                if (donor == null)
                    donor = c;
            }

            string key = Path.GetFileName(p[0].Trim());
            if (key.Length == 0)
                continue;

            var row = new Row(p[pathIdx].Trim(), gx, donor);
            bool byMtd = key.EndsWith(".mtd", StringComparison.OrdinalIgnoreCase);

            if (byMtd)
                Add(map._mtd, map._mtdRx, key, row);
            else
                Add(map._name, map._nameRx, key, row);

            for (int k = 1; k < pathIdx; k++)
            {
                string alias = Path.GetFileName(p[k].Trim());
                if (alias.EndsWith(".mtd", StringComparison.OrdinalIgnoreCase))
                    Add(map._mtd, map._mtdRx, alias, row);
            }

            loaded++;
        }

        if (loaded == 0)
            throw new InvalidDataException("matmap bez wpisow");

        return map;
    }

    private static void Add(Dictionary<string, Row> exact, List<(Regex, Row)> rx, string key, Row row)
    {
        exact[Norm(key)] = row;

        if (key.Contains('['))
            rx.Add((new Regex("^" + Regex.Escape(key)
                .Replace(@"\[", "[").Replace(@"\]", "]") + "$", RegexOptions.IgnoreCase), row));

        if (key.IndexOfAny(new[] { '*', '?' }) >= 0)
            rx.Add((new Regex("^" + Regex.Escape(key)
                .Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase), row));
    }

    // Nazwa ma priorytet: czesc moze dzielic MTD z inna (wings i emissive), a roznic sie nazwa.
    public Row? Resolve(string? materialName, string mtd) =>
        Match(_name, _nameRx, materialName) ?? Match(_mtd, _mtdRx, mtd);

    private static Row? Match(Dictionary<string, Row> exact, List<(Regex, Row)> rx, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (exact.TryGetValue(Norm(value), out Row? hit))
            return hit;

        foreach (var (r, row) in rx)
            if (r.IsMatch(value))
                return row;

        return null;
    }
}