using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

sealed partial class Deck
{
    readonly ClientWebSocket ws = new();
    readonly SemaphoreSlim sender = new(1,1);
    readonly Trainer trainer = new(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..")));
    PluginLanguage language = null!;
    volatile DeckSession? session;
    bool online => session != null;
    sealed record VisibleKey(string Icon, Step[] Actions, bool Group);
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,VisibleKey> visible=new();
    readonly Dictionary<string,string> lastImages=new();
    readonly SemaphoreSlim painting=new(1,1);

    async Task Paint(string context,VisibleKey key,string state)
    {
        await painting.WaitAsync();
        try {
            if(!visible.TryGetValue(context,out var current) || !ReferenceEquals(current,key)) return;
            var image=state.Length>0 ? key.Icon+"-"+state : key.Icon;
            if(lastImages.GetValueOrDefault(context)==image) return;
            await Send(new { @event="setImage",context,payload=new {image=Icons.Data(image),target=0}});
            lastImages[context]=image;
        } finally { painting.Release(); }
    }

    // Only the status loop owns the session. A catalog read can take many
    // seconds or fail on a dynamic page without taking live switches offline.
    readonly SemaphoreSlim wake = new(0, 1);
    void Wake()
    {
        try { wake.Release(); } catch (SemaphoreFullException) { /* coalesced */ }
    }

    async Task Refresh(DeckSession? session)
    {
        var keys = visible.ToArray();
        var groups = keys.SelectMany(e => e.Value.Actions).GroupBy(s => s.Id).ToArray();
        var toggles = new HashSet<Binding>();
        var requests = new List<Binding>();
        foreach (var group in groups) {
            var b = group.Key;
            var spec = trainer.KnownSpec(b.Page, b.Title, b.Row);
            bool toggle = group.Any(s => s.Switch) || spec?.FirstOrDefault() == "toggle";
            if (toggle) toggles.Add(b);
            // Old assignments may predate rowType. The first snapshot can
            // identify a toggle even before its spec has been discovered.
            if (toggle || (session?.Batched == true && spec == null)) requests.Add(b);
        }
        var values = new Dictionary<Binding, string>();
        if (session != null) {
            foreach (var batch in Trainer.Batches(requests))
                foreach (var item in await trainer.Switches(session, batch)) values[item.Key] = item.Value;
        }
        foreach (var entry in keys) {
            var key = entry.Value;
            string state;
            if (key.Group) state = GroupState(key.Actions, values, toggles);
            else {
                var id = key.Actions[0].Id;
                state = values.GetValueOrDefault(id, toggles.Contains(id) ? "unknown" : "");
            }
            await Paint(entry.Key, key, state);
        }
    }

    async Task Watch()
    {
        long nextHello = 0;
        while (ws.State == WebSocketState.Open) {
            try {
                if (session == null || Environment.TickCount64 >= nextHello) {
                    var current = await trainer.Hello();
                    if (current != session) session = current;
                    nextHello = Environment.TickCount64 + 5000;
                }
                await Refresh(session);
            } catch (WebSocketException) { return; }
            catch (Exception e) when (TransportError(e)) {
                session = null;
                try { await Refresh(null); } catch (WebSocketException) { return; }
            }
            // Never replay a key press. Only a read is scheduled on a wake-up.
            await wake.WaitAsync(online ? 650 : 550);
        }
    }

    static bool TransportError(Exception e) => e is IOException or TimeoutException or OperationCanceledException
        or InvalidDataException or UnauthorizedAccessException;
    static string Value(JsonElement obj,string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name,out var v) && v.ValueKind==JsonValueKind.String ? v.GetString()! : "";
    static JsonElement Child(JsonElement obj,string name) =>
        obj.ValueKind==JsonValueKind.Object && obj.TryGetProperty(name,out var v) ? v : default;
    async Task Send(object msg) {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(msg,Trainer.Json);
        await sender.WaitAsync();
        try {
            if (ws.State == WebSocketState.Open)
                await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
        }
        finally { sender.Release(); }
    }

    async Task Discover()
    {
        DeckSession? indexed = null;
        var pending = new Queue<Page>();
        var checkedAt = new Dictionary<Binding, long>();
        while (ws.State == WebSocketState.Open) {
            var current = session;
            if (current == null) { await Task.Delay(250); continue; }
            try {
                if (!ReferenceEquals(current, indexed)) {
                    // Let the first status poll finish before scanning menus.
                    await Task.Delay(current.Batched ? 300 : 1400);
                    if (!ReferenceEquals(current, session)) continue;
                    await trainer.Index();
                    pending = new Queue<Page>(trainer.Snapshot());
                    indexed = current;
                    checkedAt.Clear();
                }
                var assigned = visible.Values.SelectMany(k => k.Actions)
                    .Where(s => s.Id.Row.Length > 0).Select(s => s.Id).ToHashSet();
                foreach (var k in checkedAt.Keys.Where(k => !assigned.Contains(k)).ToArray()) checkedAt.Remove(k);
                bool read = false;
                foreach (var b in assigned) {
                    if (checkedAt.GetValueOrDefault(b) > Environment.TickCount64) continue;
                    try {
                        await trainer.ReadSpec(b.Page, b.Title, b.Row);
                        checkedAt[b] = trainer.KnownSpec(b.Page, b.Title, b.Row) != null
                            ? long.MaxValue : Environment.TickCount64 + 3000;
                    } catch (Exception e) when (TransportError(e)) {
                        checkedAt[b] = Environment.TickCount64 + 15000;
                    }
                    read = true;
                    break;
                }
                if (!ReferenceEquals(current, session)) continue;
                if (pending.TryDequeue(out var page)) await trainer.ReadPage(page.Key, page.Title, true);
                else if (!read) await Task.Delay(1000);
            } catch (Exception e) when (TransportError(e)) { await Task.Delay(1000); }
        }
    }

    object View(string id,string query,int offset)
    {
        const int limit=32;
        var pages=trainer.Snapshot().ToDictionary(p=>p.Id);
        var root=pages.Values.FirstOrDefault(p=>p.Key=="main_menu") ?? pages.Values.First();
        var paths=new Dictionary<string,string> { [root.Id]="" };
        Queue<Page> pending=new(); pending.Enqueue(root);
        while(pending.TryDequeue(out var page)) {
            foreach(var r in page.Rows) {
                if(r.Target==null || !pages.TryGetValue(r.Target+"\t"+r.TargetTitle,out var child)) continue;
                if(paths.TryAdd(child.Id,(paths[page.Id]+" › "+r.Label).TrimStart(' ','›'))) pending.Enqueue(child);
            }
        }
        var entries=new List<object>();
        bool search=!string.IsNullOrWhiteSpace(query);
        var current=pages.GetValueOrDefault(id) ?? root;
        var extra=id=="@more";
        if(extra && !search) {
            foreach(var p in pages.Values.Where(p=>!paths.ContainsKey(p.Id)).OrderBy(p=>p.Title))
                entries.Add(new {label=p.Title,target=p.Id});
        } else {
            var words=query.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            foreach(var p in search ? pages.Values.AsEnumerable() : new[]{current}) {
                var path=paths.GetValueOrDefault(p.Id,p.Title);
                var duplicates=p.Rows.GroupBy(r=>r.Key).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
                foreach(var r in p.Rows) {
                    var text=r.Label+" "+r.Key+" "+path;
                    if(search && !words.All(w=>text.Contains(w,StringComparison.OrdinalIgnoreCase))) continue;
                    entries.Add(new {label=r.Label, pageKey=p.Key,pageTitle=p.Title,rowKey=r.Key,path,kind=r.Spec?.FirstOrDefault(),
                        icon=Icons.TrainerIcon(r.Key,path),target=r.Target==null ? null : r.Target+"\t"+r.TargetTitle,ambiguous=duplicates.Contains(r.Key)});
                }
            }
            if(!search && current.Id==root.Id && paths.Count<pages.Count) entries.Add(new {label=language.Text["more"],target="@more"});
        }
        offset=Math.Clamp(offset,0,Math.Max(0,(entries.Count-1)/limit*limit));
        return new {entries=entries.Skip(offset).Take(limit),count=entries.Count,offset,limit,online,
            title=search ? language.Text["results"] : extra ? language.Text["more"] : current.Id==root.Id ? language.Text["home"] : paths.GetValueOrDefault(current.Id,current.Title),
            id=extra ? id : current.Id};
    }

    async Task Handle(JsonElement msg)
    {
        string context=Value(msg,"context"), action=Value(msg,"action"), ev=Value(msg,"event");
        var payload=Child(msg,"payload");
        try {
            if(ev=="willDisappear") {
                visible.TryRemove(context,out _);
                await painting.WaitAsync();
                try { lastImages.Remove(context); } finally { painting.Release(); }
            } else if(ev=="sendToPlugin" && Value(payload,"request")=="spec") {
                var page=Value(payload,"pageKey");var title=Value(payload,"pageTitle");var row=Value(payload,"rowKey");
                var token=Value(payload,"token");
                async Task ReplySpec(string[]? spec)=>await Send(new {@event="sendToPropertyInspector",context,action,payload=new {spec,token,request="spec"}});
                await ReplySpec(trainer.KnownSpec(page,title,row));
                if(online) await ReplySpec(await trainer.ReadSpec(page,title,row));
            } else if(ev=="sendToPlugin") {
                string id=Value(payload,"id"), query=Value(payload,"query");
                int.TryParse(Value(payload,"offset"),out var offset);
                var token=Value(payload,"token");
                var strings = Value(payload,"localize")=="yes" ? language.Text : null;
                async Task Reply() => await Send(new { @event="sendToPropertyInspector",context,action,payload=new {token,strings,lang=language.Code,view=View(id,query,offset)}});
                await Reply();
                if(online && query.Length==0 && Value(payload,"live")=="yes") {
                    var page=trainer.Snapshot().FirstOrDefault(p=>p.Id==id || (id=="" && p.Key=="main_menu"));
                    if(page!=null) { await trainer.ReadPage(page.Key,page.Title); await Reply(); }
                }
            } else if(ev=="keyDown" || ev=="willAppear" || ev=="didReceiveSettings") {
                var settings=Child(payload,"settings");
                bool group = action == GroupAction;
                if(ev!="keyDown") {
                    var cycle = ConfigureCycle(context, settings);
                    var label=Value(settings,"caption");
                    if(label.Length==0) label=Value(settings,"label");
                    string icon=
                        Icons.TrainerIcon(Value(settings,"rowKey"),Value(settings,"iconPath")+" "+Value(settings,"pageTitle"));
                    string page=Value(settings,"pageKey"),title=Value(settings,"pageTitle"),row=Value(settings,"rowKey");
                    bool toggle=Value(settings,"rowType")=="toggle" || trainer.KnownSpec(page,title,row)?.FirstOrDefault()=="toggle";
                    if (group && string.IsNullOrWhiteSpace(label)) label = language.Text["symbols"].Split('|')[0];
                    var key = group
                        ? new VisibleKey(GroupIcon(Value(settings,"icon")), Steps(settings), true)
                        : new VisibleKey(icon, [new Step(new Binding(page,title,row),toggle ? "toggle" : "", "", "")], false);
                    if (ev == "willAppear" || !visible.TryGetValue(context, out var old) ||
                        key.Icon != old.Icon || key.Group != old.Group || !key.Actions.SequenceEqual(old.Actions)) {
                        visible[context] = key;
                        await Paint(context, key, key.Actions.Any(s => s.Switch) ? "unknown" : "");
                        Wake();
                    }
                    await Send(new { @event="setTitle",context,payload=new {title=cycle != null && cycle.Last.Length != 0 ? CycleLabel(settings, cycle.Last) : label.Length==0 ? null : Wrap(label),target=0}});
                    return;
                }
                if (group) { await RunGroup(settings); return; }
                if (Value(settings,"presetKind")=="cycle") { await RunCycle(context,settings); return; }
                await trainer.Run(Value(settings,"pageKey"),Value(settings,"pageTitle"),Value(settings,"rowKey"),Value(settings,"presetKind"),Value(settings,"presetValue"));
                Wake();
            }
        } catch(Exception ex) {
            if(ev=="keyDown") {
                await Send(new { @event="showAlert",context});
                await Send(new { @event="logMessage",payload=new {message="Kerosene: "+ex.Message}});
            }
        }
    }

    static string Wrap(string text)
    {
        var lines=new List<string>(); string line="";
        foreach(string word in text.Split(' ',StringSplitOptions.RemoveEmptyEntries)) {
            if(line.Length!=0 && line.Length+1+word.Length>11) { lines.Add(line); line=""; }
            line=(line+" "+word).TrimStart();
        }
        lines.Add(line);
        return string.Join("\n",lines);
    }

    async Task Start(Dictionary<string,string> args)
    {
        language=PluginLanguage.Load(Path.Combine(AppContext.BaseDirectory,".."),args.GetValueOrDefault("-info"));
        var port=int.Parse(args["-port"]);
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"),CancellationToken.None);
        await Send(new { @event=args["-registerEvent"],uuid=args["-pluginUUID"]});
        _=Discover();
        _=Watch();
        var buffer=new byte[16384];
        while(ws.State==WebSocketState.Open) {
            using var stream=new MemoryStream();
            WebSocketReceiveResult result;
            do {
                result=await ws.ReceiveAsync(new ArraySegment<byte>(buffer),CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close) {
                    await sender.WaitAsync();
                    try {
                        if (ws.State == WebSocketState.CloseReceived)
                            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
                    } finally { sender.Release(); }
                    return;
                }
                stream.Write(buffer,0,result.Count);
                if(stream.Length>4*1024*1024) return;
            } while(!result.EndOfMessage);
            using var doc=JsonDocument.Parse(stream.ToArray());
            _=Handle(doc.RootElement.Clone());
        }
    }
    static async Task Main(string[] args)
    {
        var values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i+1<args.Length;i+=2) values[args[i]]=args[i+1];
        if(values.ContainsKey("-port")) {
            try { await new Deck().Start(values); }
            catch(WebSocketException) { /* Stream Deck closed its connection. */ }
        }
    }
}
