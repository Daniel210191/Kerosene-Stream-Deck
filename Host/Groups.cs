using System.Globalization;
using System.Text;
using System.Text.Json;

sealed partial class Deck
{
    const string GroupAction = "dev.kerosene.controls.group";
    const int MaxSteps = 16;
    readonly SemaphoreSlim groupLock = new(1, 1);
    sealed record Step(Binding Id, string Type, string Kind, string Value)
    {
        public bool Switch => Type == "toggle" || Kind == "toggle";
        public string Target => Kind == "toggle" && Value == "off" ? "off" : "on";
    }

    static Step[] Steps(JsonElement settings)
    {
        var list = Child(settings, "steps");
        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > MaxSteps) return [];
        return list.EnumerateArray().Select(s => new Step(
            new Binding(Value(s, "pageKey"), Value(s, "pageTitle"), Value(s, "rowKey")),
            Value(s, "rowType"), Value(s, "presetKind"), Value(s, "presetValue"))).ToArray();
    }

    static string GroupIcon(string icon) => icon switch {
        "car" or "wanted" or "shield" or "health" or "focus" or "pin" or "world" or "person" => icon,
        _ => "group"
    };

    static string GroupState(Step[] steps, Dictionary<Binding, string> values, HashSet<Binding> toggles)
    {
        int count = 0, matched = 0;
        foreach (var s in steps) {
            if (!values.TryGetValue(s.Id, out var value)) {
                if (s.Switch || toggles.Contains(s.Id)) return "unknown";
                continue;
            }
            count++;
            if (value == s.Target) matched++;
        }
        if (count == 0) return "";
        return matched == count ? "on" : matched == 0 ? "off" : "mixed";
    }

    static bool ValidPreset(Step step, string[] spec)
    {
        if (step.Kind == "") return step.Value == "" && !step.Switch;
        if (step.Kind != spec.FirstOrDefault() || !Trainer.ValidField(step.Value)) return false;
        switch (step.Kind) {
            case "toggle": return step.Value is "on" or "off";
            case "list": return spec.Skip(1).Contains(step.Value);
            case "text": return spec.Length > 1 && int.TryParse(spec[1], out int max) &&
                !string.IsNullOrWhiteSpace(step.Value) && Encoding.UTF8.GetByteCount(step.Value) <= max;
            case "int":
            case "real":
                static bool Number(string s, out decimal d) =>
                    decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
                if (step.Kind == "int" && !int.TryParse(step.Value, NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out _)) return false;
                return spec.Length >= 4 && Number(step.Value, out var x) &&
                    Number(spec[1], out var lo) && Number(spec[2], out var hi) && Number(spec[3], out var delta)
                    && delta > 0 && x >= lo && x <= hi && (x == hi || (x - lo) % delta == 0);
            default: return false;
        }
    }

    async Task RunGroup(JsonElement settings)
    {
        var steps = Steps(settings);
        var mode = Value(settings,"mode");
        if (steps.Length == 0 || mode is not ("" or "apply" or "switch") ||
            steps.Select(s => s.Id).Distinct().Count() != steps.Length ||
            steps.Any(s => !Trainer.ValidField(s.Id.Page) || !Trainer.ValidField(s.Id.Title) || !Trainer.ValidField(s.Id.Row)))
            throw new InvalidDataException("Invalid or empty group.");
        // Never queue a second press behind an unfinished group. In particular,
        // retries could repeat one-shot actions that the game already accepted.
        if (!await groupLock.WaitAsync(0)) throw new IOException("Group already running.");
        try {
            using var deadline = new CancellationTokenSource(3000);
            var active = await trainer.Hello();
            var states = new Dictionary<Binding,string>();
            foreach (var batch in Trainer.Batches(steps.Select(s => s.Id))) {
                deadline.Token.ThrowIfCancellationRequested();
                foreach (var pair in await trainer.Switches(active, batch)) states[pair.Key] = pair.Value;
            }
            // Check every non-switch and preset before issuing the first command.
            // A stale switch must never silently become a plain toggle or action.
            for (int i = 0; i < steps.Length; i++) {
                deadline.Token.ThrowIfCancellationRequested();
                var s = steps[i];
                if (states.ContainsKey(s.Id)) {
                    if (s.Kind is not ("" or "toggle") || s.Kind == "toggle" && !ValidPreset(s, ["toggle"]))
                        throw new InvalidDataException("Switch mismatch at step " + (i + 1));
                    continue;
                }
                if (s.Switch) throw new IOException("Switch unavailable at step " + (i + 1));
                var spec = await trainer.ReadSpec(s.Id.Page, s.Id.Title, s.Id.Row);
                if (spec.FirstOrDefault() == "toggle" || !ValidPreset(s, spec))
                    throw new InvalidDataException("Value unavailable at step " + (i + 1));
            }
            if (mode == "switch" && states.Count == 0) throw new InvalidDataException("No readable switches.");
            bool reverse = mode == "switch" && steps.All(s => !states.TryGetValue(s.Id, out var v) || s.Target == v);
            if ((states.Count != steps.Length || !active.Batched) && await trainer.Hello() != active)
                throw new IOException("Trainer changed during group preparation.");
            int total = reverse ? states.Count : steps.Length;
            int position = 0;
            for (int i = 0; i < steps.Length; i++) {
                var s = steps[i];
                if (reverse && !states.ContainsKey(s.Id)) continue;
                var (page, title, row) = s.Id;
                ++position;
                if (ws.State != System.Net.WebSockets.WebSocketState.Open || (session != null && session != active))
                    throw new IOException("Session changed.");
                try {
                    if (states.ContainsKey(s.Id)) {
                        var target = reverse ? (s.Target == "on" ? "off" : "on") : s.Target;
                        // Kerosene invokes the toggle callback only when the value changes.
                        await trainer.Run(page, title, row, "toggle", target, deadline.Token);
                    } else {
                        await trainer.Run(page, title, row, s.Kind, s.Value, deadline.Token);
                    }
                } catch (Exception e) when (TransportError(e)) {
                    throw new IOException($"Group stopped at {position}/{total} ({row}): {e.Message}", e);
                }
            }
        } finally {
            groupLock.Release();
            Wake();
        }
    }
}
