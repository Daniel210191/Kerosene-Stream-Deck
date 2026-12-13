using System.IO.Pipes;
using System.Text;
using System.Text.Json;

sealed record Row(string Key, string Label, string? Target = null, string? TargetTitle = null);
sealed record Page(string Key, string Title, Row[] Rows)
{
    internal string Id => Key + "\t" + Title;
}

sealed class Trainer
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    readonly SemaphoreSlim io = new(1, 1);
    readonly Dictionary<string, Page> pages = new();
    readonly string cache;
    readonly object gate = new();

    public Trainer(string plugin)
    {
        cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Kerosene", "StreamDeck", "catalog-v1.json");
        Load(Path.Combine(plugin, "catalog.json"));
        if (File.Exists(cache)) Load(cache);
    }

    void Load(string path)
    {
        try {
            var entries = JsonSerializer.Deserialize<Page[]>(File.ReadAllText(path), Json);
            if (entries is not { Length: > 0 } ||
                !entries.Any(p => p?.Key == "main_menu") ||
                entries.Any(p => p == null || string.IsNullOrEmpty(p.Key) || string.IsNullOrEmpty(p.Title) ||
                    p.Rows == null || p.Rows.Any(r => r == null || string.IsNullOrEmpty(r.Key) || string.IsNullOrEmpty(r.Label)))) return;
            pages.Clear();
            foreach (var p in entries) pages[p.Id] = p;
        } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
    }

    public Page[] Snapshot() { lock (gate) return pages.Values.ToArray(); }

    void Save()
    {
        lock (gate) {
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            File.WriteAllText(cache + ".tmp", JsonSerializer.Serialize(pages.Values, Json));
            File.Move(cache + ".tmp", cache, true);
        }
    }

    async Task<string[][]> Request(params string[] fields)
    {
        if (fields.Any(s => string.IsNullOrEmpty(s) || s.Length >= 800 || s.IndexOfAny(['\r','\n','\t']) >= 0))
            throw new InvalidDataException("Ungültige Menükennung.");
        // A backlog of button presses must not execute seconds later when the game returns.
        using var dispatch = new CancellationTokenSource();
        if (fields[0] == "run") dispatch.CancelAfter(650);
        await io.WaitAsync(dispatch.Token);
        try {
            using var timeout = new CancellationTokenSource(2500);
            using var pipe = new NamedPipeClientStream(".", "Kerosene.StreamDeck.v1",
                PipeDirection.InOut, PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Identification);
            using var writeTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, dispatch.Token);
            await pipe.ConnectAsync(480, writeTimeout.Token);
            var request = Encoding.UTF8.GetBytes(string.Join('\t', fields) + "\n");
            await pipe.WriteAsync(request, writeTimeout.Token);
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            List<string[]> lines = [];
            while (lines.Count < 256) {
                var line = await reader.ReadLineAsync(timeout.Token);
                if (line == null) throw new EndOfStreamException();
                if (line == ".") break;
                lines.Add(line.Split('\t'));
            }
            if (lines.Count == 0 || lines[0][0] != "OK") throw new IOException(lines.FirstOrDefault()?.LastOrDefault() ?? "Keine Antwort.");
            return lines.ToArray();
        } finally { io.Release(); }
    }

    async Task<List<string[]>> ReadAll(params string[] prefix)
    {
        var offset = 0;
        var result = new List<string[]>();
        for (var batch = 0; batch < 8192; batch++) {
            var lines = await Request([..prefix, offset.ToString()]);
            result.AddRange(lines.Skip(1).Where(x => x.Length >= 2));
            if (lines[0].Length != 2 || !int.TryParse(lines[0][1], out var next))
                throw new InvalidDataException("Ungültiger Katalog.");
            if (next == -1) return result;
            if (next <= offset) break;
            offset = next;
        }
        throw new InvalidDataException("Ungültige Seitennummer.");
    }

    public async Task<string> Hello() => (await Request("hello"))[0][1];

    public async Task Index()
    {
        var list = await ReadAll("pages");
        if (list.Count == 0) throw new IOException("Menü noch nicht bereit.");
        lock (gate) {
            var old = new Dictionary<string,Page>(pages);
            pages.Clear();
            foreach (var entry in list) {
                var p = new Page(entry[0], entry[1], []);
                pages[p.Id] = old.GetValueOrDefault(p.Id) ?? p;
            }
        }
        Save();
    }

    public async Task ReadPage(string key, string title, bool passive = false)
    {
        var rows = await ReadAll(passive ? "peek" : "rows", key, title);
        var page = new Page(key, title, rows.Select(x =>
            new Row(x[0], x[1], x.ElementAtOrDefault(2), x.ElementAtOrDefault(3))).ToArray());
        lock (gate) {
            if (!pages.TryGetValue(page.Id, out var old)) return;
            if (passive && page.Rows.Length == 0 || old.Rows.SequenceEqual(page.Rows)) return;
            pages[page.Id] = page;
        }
        Save();
    }

    public Task Run(string page, string title, string key) => Request("run", page, title, key);
}
