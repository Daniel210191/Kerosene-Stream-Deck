using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

sealed class Deck
{
    readonly ClientWebSocket ws = new();
    readonly SemaphoreSlim sender = new(1,1);
    readonly Trainer trainer = new(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..")));
    PluginLanguage language = null!;
    volatile bool online;
    static string Value(JsonElement obj,string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name,out var v) && v.ValueKind==JsonValueKind.String ? v.GetString()! : "";
    static JsonElement Child(JsonElement obj,string name) =>
        obj.ValueKind==JsonValueKind.Object && obj.TryGetProperty(name,out var v) ? v : default;
    async Task Send(object msg) {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(msg,Trainer.Json);
        await sender.WaitAsync();
        try { await ws.SendAsync(bytes,WebSocketMessageType.Text,true,CancellationToken.None); }
        finally { sender.Release(); }
    }

    async Task Discover()
    {
        string previous="";
        while(ws.State==WebSocketState.Open) {
            try {
                string session=await trainer.Hello();
                online=true;
                if(session!=previous) {
                    await trainer.Index();
                    foreach(var page in trainer.Snapshot()) await trainer.ReadPage(page.Key,page.Title,true);
                    previous=session;
                }
            } catch { online=false; previous=""; }
            await Task.Delay(6000);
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
                    entries.Add(new {label=r.Label, pageKey=p.Key,pageTitle=p.Title,rowKey=r.Key,path,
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
            if(ev=="sendToPlugin") {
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
                if(ev!="keyDown") {
                    var label=Value(settings,"caption");
                    if(label.Length==0) label=Value(settings,"label");
                    string icon=
                        Icons.TrainerIcon(Value(settings,"rowKey"),Value(settings,"iconPath")+" "+Value(settings,"pageTitle"));
                    await Send(new { @event="setImage",context,payload=new {image=Icons.Data(icon),target=0}});
                    await Send(new { @event="setTitle",context,payload=new {title=label.Length==0 ? null : Wrap(label),target=0}});
                    return;
                }
                await trainer.Run(Value(settings,"pageKey"),Value(settings,"pageTitle"),Value(settings,"rowKey"));
                await Send(new { @event="showOk",context});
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
        var buffer=new byte[16384];
        while(ws.State==WebSocketState.Open) {
            using var stream=new MemoryStream();
            WebSocketReceiveResult result;
            do {
                result=await ws.ReceiveAsync(new ArraySegment<byte>(buffer),CancellationToken.None);
                if(result.MessageType==WebSocketMessageType.Close) return;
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
