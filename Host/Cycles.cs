using System.Collections.Concurrent;
using System.Text.Json;

sealed partial class Deck
{
    // One cursor per Stream Deck key. The bridge only exposes live state for
    // switches, so never guess the trainer's current list selection.
    sealed class Cycle(Binding id, string[] choices)
    {
        public readonly Binding Id = id;
        public readonly string[] Choices = choices;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public volatile string Last = "";
        public int Pending;
        public bool Matches(Cycle other) => Id == other.Id && Choices.SequenceEqual(other.Choices);
    }
    readonly ConcurrentDictionary<string, Cycle> cycles = new();

    Cycle? ConfigureCycle(string context, JsonElement settings)
    {
        if (Value(settings, "presetKind") != "cycle") {
            cycles.TryRemove(context, out _);
            return null;
        }
        var values = Child(settings, "cycleValues");
        var choices = values.ValueKind == JsonValueKind.Array
            ? values.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : "").ToArray()
            : Array.Empty<string>();
        var next = new Cycle(new Binding(Value(settings,"pageKey"), Value(settings,"pageTitle"), Value(settings,"rowKey")), choices);
        return cycles.AddOrUpdate(context, next, (_, old) => next.Matches(old) ? old : next);
    }

    static string CycleLabel(JsonElement settings, string last)
    {
        var caption = Value(settings,"caption");
        var split = last.IndexOf(" (", StringComparison.Ordinal);
        var shortName = split > 0 ? last[..split] : last;
        return caption.Length == 0 ? Wrap(shortName) : caption + "\n" + shortName;
    }

    async Task RunCycle(string context, JsonElement settings)
    {
        var c = ConfigureCycle(context, settings)!;
        var id = c.Id;
        if (!Trainer.ValidField(id.Page) || !Trainer.ValidField(id.Title) || !Trainer.ValidField(id.Row)
            || c.Choices.Length < 2 || c.Choices.Any(v => !Trainer.ValidField(v))
            || c.Choices.Distinct().Count() != c.Choices.Length)
            throw new InvalidDataException("Select at least two different values for this key.");
        // Serialize quick taps. Only advance once the trainer acknowledges a preset.
        if (Interlocked.Increment(ref c.Pending) > 4) {
            Interlocked.Decrement(ref c.Pending);
            throw new IOException("Too many pending key presses.");
        }
        await c.Gate.WaitAsync();
        try {
            if (cycles.GetValueOrDefault(context) != c) return;
            var spec = await trainer.ReadSpec(id.Page, id.Title, id.Row);
            if (spec.FirstOrDefault() != "list" || c.Choices.Except(spec.Skip(1)).Any())
                throw new InvalidDataException("A selected value is no longer available.");
            if (cycles.GetValueOrDefault(context) != c) return;
            var next = c.Choices[(Array.IndexOf(c.Choices, c.Last) + 1) % c.Choices.Length];
            await trainer.Run(id.Page, id.Title, id.Row, "list", next);
            c.Last = next;
            Wake();
            if (cycles.GetValueOrDefault(context) == c && visible.ContainsKey(context))
                await Send(new { @event="setTitle",context,payload=new {title=CycleLabel(settings, next),target=0}});
        } finally {
            Interlocked.Decrement(ref c.Pending);
            c.Gate.Release();
        }
    }
}
