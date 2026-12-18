using System.IO.Pipes;
using System.Text;
using System.Text.Json;

sealed record Row(string Key, string Label, string? Target = null, string? TargetTitle = null, string[]? Spec = null);
sealed record Page(string Key, string Title, Row[] Rows)
{
    internal string Id => Key + "\t" + Title;
}

sealed record DeckSession(string Id, bool Batched);
readonly record struct Binding(string Page, string Title, string Row);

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
            var merged = entries.Select(p => WithKnownSpecs(p)).ToArray();
            pages.Clear();
            foreach (var p in merged) pages[p.Id] = p;
        } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
    }

    Page WithKnownSpecs(Page page)
    {
        if (!pages.TryGetValue(page.Id, out var old)) return page;
        var known = old.Rows.Where(r=>r.Spec!=null).GroupBy(r=>r.Key)
            .Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.First().Spec);
        return page with { Rows=page.Rows.Select(r=>r.Spec!=null ? r : r with { Spec=known.GetValueOrDefault(r.Key) }).ToArray() };
    }
    public string[]? KnownSpec(string page,string title,string key)
    {
        lock(gate) return pages.GetValueOrDefault(page+"\t"+title)?.Rows.FirstOrDefault(r=>r.Key==key)?.Spec;
    }
    public async Task<string[]> ReadSpec(string page,string title,string key)
    {
        var lines=await Request("spec",page,title,key);
        var spec=lines[0].Skip(1).ToArray();
        lock(gate) {
            if(!pages.TryGetValue(page+"\t"+title,out var p)) return spec;
            int index=Array.FindIndex(p.Rows,r=>r.Key==key);
            if(index<0 || p.Rows[index].Spec?.SequenceEqual(spec)==true) return spec;
            var rows=(Row[])p.Rows.Clone();
            rows[index]=rows[index] with {Spec=spec};
            pages[p.Id]=p with {Rows=rows};
        }
        Save();
        return spec;
    }
    public async Task<Dictionary<string,string>> States(string page,string title,string[] keys)
    {
        var lines=await Request(["states",page,title,..keys]);
        return lines.Skip(1).Where(x=>x.Length==2 && (x[1]=="on" || x[1]=="off")).ToDictionary(x=>x[0],x=>x[1]);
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

    sealed class Rejected(string message) : IOException(message);
    internal static bool ValidField(string s) => !string.IsNullOrEmpty(s) && Encoding.UTF8.GetByteCount(s) < 800
        && s.IndexOfAny(['\r', '\n', '\t']) < 0;

    Task<string[][]> Request(params string[] fields) => Request(CancellationToken.None, fields);

    async Task<string[][]> Request(CancellationToken deadline, params string[] fields)
    {
        if (fields.Any(s => !ValidField(s)))
            throw new InvalidDataException("Ungültige Menükennung.");
        // A backlog of button presses must not execute seconds later when the game returns.
        using var dispatch = CancellationTokenSource.CreateLinkedTokenSource(deadline);
        if (fields[0] is "run" or "preset") dispatch.CancelAfter(650);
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
            if (lines.Count == 0 || lines.Count == 256) throw new InvalidDataException("Incomplete reply.");
            if (lines[0][0] != "OK") throw new Rejected(lines.FirstOrDefault()?.LastOrDefault() ?? "Keine Antwort.");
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

    public async Task<DeckSession> Hello()
    {
        var hello = (await Request("hello"))[0];
        if (hello.Length < 2 || hello[1].Length == 0) throw new InvalidDataException("Invalid trainer handshake.");
        return new DeckSession(hello[1], hello.Skip(2).Contains("switches"));
    }

    // Match the bridge's 4096-byte pipe read and 16-row limit, including
    // tabs and the trailing newline. Character counts alone miss UTF-8.
    internal static IEnumerable<Binding[]> Batches(IEnumerable<Binding> source)
    {
        const int header = 9; // "switches\n"
        var batch = new List<Binding>(16);
        int size = header;
        foreach (var b in source) {
            if (!ValidField(b.Page) || !ValidField(b.Title) || !ValidField(b.Row)) continue;
            int extra = 3 + Encoding.UTF8.GetByteCount(b.Page) + Encoding.UTF8.GetByteCount(b.Title)
                          + Encoding.UTF8.GetByteCount(b.Row);
            if (size + extra > 4096 || batch.Count == 16) {
                yield return batch.ToArray();
                batch.Clear();
                size = header;
            }
            batch.Add(b);
            size += extra;
        }
        if (batch.Count > 0) yield return batch.ToArray();
    }

    public async Task<Dictionary<Binding, string>> Switches(DeckSession session, Binding[] batch)
    {
        var result = new Dictionary<Binding, string>();
        if (session.Batched) {
            var fields = batch.SelectMany(b => new[] { b.Page, b.Title, b.Row });
            var lines = await Request(["switches", ..fields]);
            if (lines[0].Length < 2 || lines[0][1] != session.Id)
                throw new IOException("Trainer changed during refresh.");
            foreach (var row in lines.Skip(1)) {
                if (row.Length != 2 || !int.TryParse(row[0], out int i) || (uint)i >= batch.Length ||
                    row[1] is not ("on" or "off") || !result.TryAdd(batch[i], row[1]))
                    throw new InvalidDataException("Invalid switch reply.");
            }
        } else {
            // Previous releases support one page per request.
            foreach (var group in batch.GroupBy(b => (b.Page, b.Title))) {
                try {
                    var states = await States(group.Key.Page, group.Key.Title, group.Select(b => b.Row).ToArray());
                    foreach (var b in group)
                        if (states.TryGetValue(b.Row, out string? state)) result.Add(b, state);
                } catch (Rejected) { /* Stale binding on an older trainer. */ }
            }
        }
        return result;
    }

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
            page=WithKnownSpecs(page);
            if (passive && page.Rows.Length == 0 || old.Rows.SequenceEqual(page.Rows)) return;
            pages[page.Id] = page;
        }
        Save();
    }

    public Task Run(string page, string title, string key, string kind, string value, CancellationToken deadline = default) =>
        kind.Length == 0 ? Request(deadline, "run", page, title, key) : Request(deadline, "preset", page, title, key, kind, value);
}
