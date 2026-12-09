using System.Globalization;
using System.Text;

namespace XeneonDeck.Integrations.Calendar;

/// <summary>Ein Termin, bereits in Ortszeit. Ganztaegig: Start/End sind Datumswerte, End exklusiv.</summary>
internal sealed record CalEvent(string Uid, string Title, DateTime Start, DateTime End, bool AllDay, string? Location, string? Description);

/// <summary>
/// Liest iCalendar-Daten (RFC 5545) und rechnet Wiederholungen (RRULE, RDATE, EXDATE, RECURRENCE-ID) fuer
/// einen Zeitraum aus. Bewusst ohne Fremdbibliothek: Es geht nur um Termine (VEVENT) zum Anzeigen.
/// Zeitzonen kommen ueber TZID (IANA wie "Europe/Berlin" oder Windows-Namen wie "W. Europe Standard Time").
/// </summary>
internal static class ICalendar
{
    /// <summary>Hoechstens so viele Termine je Datei, damit eine riesige Datei die App nicht lahmlegt.</summary>
    public const int MaxEvents = 3000;

    /// <summary>Kalendername aus X-WR-CALNAME (ICS-Abos), sonst null.</summary>
    public static string? CalendarName(string ics)
    {
        foreach (var line in Lines(ics))
            if (line.Name == "X-WR-CALNAME" && line.Value.Length > 0) return Unescape(line.Value);
        return null;
    }

    /// <summary>Alle Termine, die den Zeitraum [from, to) (Ortszeit) beruehren, nach Beginn sortiert.</summary>
    public static List<CalEvent> Events(string ics, DateTime from, DateTime to)
    {
        var raw = Parse(ics);
        var result = new List<CalEvent>();
        // Ausnahmen (geaenderte einzelne Termine einer Serie) je UID
        var overrides = raw.Where(e => e.RecurrenceId != null).GroupBy(e => e.Uid).ToDictionary(g => g.Key, g => g.ToList());

        foreach (var e in raw)
        {
            if (result.Count >= MaxEvents) break;
            if (e.Start == null) continue;
            if (e.RecurrenceId != null)
            {
                if (!e.Cancelled) Add(result, e, e.Start.Value, from, to);
                continue;
            }
            if (e.Cancelled) continue;
            var skip = new HashSet<DateTime>();
            foreach (var x in e.ExDates) skip.Add(x.Local);
            if (overrides.TryGetValue(e.Uid, out var ov))
                foreach (var o in ov) skip.Add(o.RecurrenceId!.Value.Local);

            foreach (var start in Occurrences(e, from, to))
            {
                if (result.Count >= MaxEvents) break;
                if (skip.Contains(start.Local)) continue;
                Add(result, e, start, from, to);
            }
        }
        result.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.AllDay.CompareTo(a.AllDay));
        return result;
    }

    private static void Add(List<CalEvent> list, RawEvent e, Stamp start, DateTime from, DateTime to)
    {
        DateTime s, en;
        if (e.AllDay)
        {
            s = start.Wall.Date;
            en = s.Add(e.Duration).Date;
            if (en <= s) en = s.AddDays(1);
        }
        else
        {
            s = start.Local;
            en = new Stamp(start.Wall.Add(e.Duration), start.Zone).Local;
            if (en < s) en = s;
        }
        if (en > from && s < to || en == s && s >= from && s < to)
            list.Add(new CalEvent(e.Uid, e.Summary, s, en, e.AllDay, e.Location, e.Description));
    }

    // ------------------------------------------------------------------ Wiederholungen

    /// <summary>Beginn aller Vorkommen, die den Zeitraum beruehren koennen (Ortszeit); das erste ist DTSTART.</summary>
    private static IEnumerable<Stamp> Occurrences(RawEvent e, DateTime from, DateTime to)
    {
        var start = e.Start!.Value;
        var all = new HashSet<DateTime>();
        var stamps = new List<Stamp>();
        // Vorkommen weit vor dem Zeitraum gar nicht erst sammeln (taegliche Serien seit Jahren)
        var earliest = from.AddDays(-1) - e.Duration;
        void Yield(Stamp s) { if (s.Wall >= earliest && all.Add(s.Wall)) stamps.Add(s); }

        Yield(start);
        foreach (var r in e.RDates) Yield(new Stamp(r.Wall, start.Zone));
        if (e.RRule is { } rule)
        {
            foreach (var wall in Expand(rule, start, e.AllDay, to))
            {
                Yield(new Stamp(wall, start.Zone));
                if (stamps.Count > MaxEvents * 4) break;
            }
        }
        return stamps.Where(s => s.Local < to).OrderBy(s => s.Wall);
    }

    /// <summary>Rechnet eine RRULE in Wandzeit der Startzone aus (FREQ DAILY bis YEARLY).</summary>
    internal static IEnumerable<DateTime> Expand(Dictionary<string, string> rule, Stamp start, bool allDay, DateTime to)
    {
        var freq = rule.GetValueOrDefault("FREQ", "");
        if (freq is not ("DAILY" or "WEEKLY" or "MONTHLY" or "YEARLY")) yield break;
        var interval = Math.Max(1, Int(rule.GetValueOrDefault("INTERVAL")) ?? 1);
        var count = Int(rule.GetValueOrDefault("COUNT"));
        Stamp? until = rule.TryGetValue("UNTIL", out var u) ? ParseStamp(u, null, out _) : null;
        var byDay = List(rule, "BYDAY").Select(ParseByDay).Where(d => d != null).Select(d => d!.Value).ToList();
        var byMonthDay = List(rule, "BYMONTHDAY").Select(Int).Where(i => i != null).Select(i => i!.Value).ToList();
        var byMonth = List(rule, "BYMONTH").Select(Int).Where(i => i is >= 1 and <= 12).Select(i => i!.Value).ToList();
        var bySetPos = List(rule, "BYSETPOS").Select(Int).Where(i => i != null).Select(i => i!.Value).ToList();
        var wkst = ParseByDay(rule.GetValueOrDefault("WKST", "MO"))?.Day ?? DayOfWeek.Monday;

        var t0 = start.Wall;
        var time = t0.TimeOfDay;
        var produced = 0;
        // Ende der Suche: etwas hinter "to", Zeitzonenversatz und Dauer spielen hier keine Rolle
        var horizon = to.AddDays(2);

        for (var period = 0; period < 100_000; period++)
        {
            List<DateTime> days;
            DateTime periodStart;
            switch (freq)
            {
                case "DAILY":
                    periodStart = t0.Date.AddDays((double)period * interval);
                    days = [periodStart];
                    if (byMonth.Count > 0) days = days.Where(d => byMonth.Contains(d.Month)).ToList();
                    if (byMonthDay.Count > 0) days = days.Where(d => MatchesMonthDay(d, byMonthDay)).ToList();
                    if (byDay.Count > 0) days = days.Where(d => byDay.Any(b => b.Day == d.DayOfWeek)).ToList();
                    break;
                case "WEEKLY":
                    {
                        var weekStart = t0.Date.AddDays(-(((int)t0.DayOfWeek - (int)wkst + 7) % 7));
                        periodStart = weekStart.AddDays(7.0 * period * interval);
                        var wanted = byDay.Count > 0 ? byDay.Select(b => b.Day).ToList() : [t0.DayOfWeek];
                        days = Enumerable.Range(0, 7).Select(i => periodStart.AddDays(i)).Where(d => wanted.Contains(d.DayOfWeek)).ToList();
                        if (byMonth.Count > 0) days = days.Where(d => byMonth.Contains(d.Month)).ToList();
                        break;
                    }
                case "MONTHLY":
                    {
                        var m = new DateTime(t0.Year, t0.Month, 1).AddMonths(period * interval);
                        periodStart = m;
                        days = byMonth.Count > 0 && !byMonth.Contains(m.Month) ? [] : MonthDays(m, t0, byDay, byMonthDay);
                        break;
                    }
                default: // YEARLY
                    {
                        var year = t0.Year + period * interval;
                        if (year > 9998) yield break;
                        periodStart = new DateTime(year, 1, 1);
                        if (byMonth.Count == 0 && byMonthDay.Count == 0 && byDay.Count == 0)
                        {
                            days = t0.Month == 2 && t0.Day == 29 && !DateTime.IsLeapYear(year) ? [] : [new DateTime(year, t0.Month, t0.Day)];
                        }
                        else if (byMonth.Count == 0 && byDay.Count > 0 && byMonthDay.Count == 0)
                        {
                            days = YearDays(year, byDay);   // z. B. BYDAY=20MO: 20. Montag im Jahr
                        }
                        else
                        {
                            var months = byMonth.Count > 0 ? byMonth : [t0.Month];
                            days = months.SelectMany(mo => MonthDays(new DateTime(year, mo, 1), t0, byDay, byMonthDay)).ToList();
                        }
                        break;
                    }
            }

            if (periodStart > horizon) yield break;
            days.Sort();
            if (bySetPos.Count > 0)
            {
                var all = days;
                days = bySetPos.Select(p => p > 0 ? (p <= all.Count ? all[p - 1] : (DateTime?)null) : (all.Count + p >= 0 ? all[all.Count + p] : null))
                    .Where(d => d != null).Select(d => d!.Value).Distinct().OrderBy(d => d).ToList();
            }

            foreach (var day in days)
            {
                var wall = allDay ? day : day + time;
                if (wall < t0) continue;
                if (until is { } un && Past(wall, start.Zone, un, allDay)) yield break;
                produced++;   // DTSTART zaehlt mit
                if (count is { } c && produced > c) yield break;
                if (wall != t0) yield return wall;
                if (wall > horizon) yield break;
            }
        }
    }

    private static bool Past(DateTime wall, TimeZoneInfo? zone, Stamp until, bool allDay)
    {
        if (allDay || until.DateOnly) return wall.Date > until.Wall.Date;
        if (until.Zone == TimeZoneInfo.Utc) return new Stamp(wall, zone).Utc > until.Wall;
        return wall > until.Wall;
    }

    private static bool MatchesMonthDay(DateTime d, List<int> byMonthDay)
    {
        var len = DateTime.DaysInMonth(d.Year, d.Month);
        return byMonthDay.Any(md => md > 0 ? d.Day == md : d.Day == len + md + 1);
    }

    /// <summary>Tage eines Monats nach BYDAY (mit Ordnungszahl wie 2MO, -1FR) und BYMONTHDAY.</summary>
    private static List<DateTime> MonthDays(DateTime month, DateTime t0, List<(int Ord, DayOfWeek Day)> byDay, List<int> byMonthDay)
    {
        var len = DateTime.DaysInMonth(month.Year, month.Month);
        var all = Enumerable.Range(0, len).Select(i => month.AddDays(i)).ToList();
        if (byDay.Count == 0 && byMonthDay.Count == 0) return t0.Day <= len ? [month.AddDays(t0.Day - 1)] : [];
        IEnumerable<DateTime> days = all;
        if (byMonthDay.Count > 0) days = days.Where(d => MatchesMonthDay(d, byMonthDay));
        if (byDay.Count > 0) days = days.Where(d => byDay.Any(b => MatchesOrdinal(d, b, all)));
        return days.ToList();
    }

    private static List<DateTime> YearDays(int year, List<(int Ord, DayOfWeek Day)> byDay)
    {
        var start = new DateTime(year, 1, 1);
        var all = Enumerable.Range(0, DateTime.IsLeapYear(year) ? 366 : 365).Select(i => start.AddDays(i)).ToList();
        return all.Where(d => byDay.Any(b => MatchesOrdinal(d, b, all))).ToList();
    }

    private static bool MatchesOrdinal(DateTime d, (int Ord, DayOfWeek Day) b, List<DateTime> scope)
    {
        if (d.DayOfWeek != b.Day) return false;
        if (b.Ord == 0) return true;
        var same = scope.Where(x => x.DayOfWeek == b.Day).ToList();
        var idx = same.IndexOf(d);
        return b.Ord > 0 ? idx == b.Ord - 1 : idx == same.Count + b.Ord;
    }

    private static (int Ord, DayOfWeek Day)? ParseByDay(string s)
    {
        s = s.Trim();
        if (s.Length < 2) return null;
        DayOfWeek? day = s[^2..] switch
        {
            "MO" => DayOfWeek.Monday, "TU" => DayOfWeek.Tuesday, "WE" => DayOfWeek.Wednesday, "TH" => DayOfWeek.Thursday,
            "FR" => DayOfWeek.Friday, "SA" => DayOfWeek.Saturday, "SU" => DayOfWeek.Sunday, _ => null,
        };
        if (day == null) return null;
        var ord = s.Length > 2 && int.TryParse(s[..^2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var o) ? o : 0;
        return (ord, day.Value);
    }

    private static IEnumerable<string> List(Dictionary<string, string> rule, string key) =>
        rule.TryGetValue(key, out var v) ? v.Split(',', StringSplitOptions.RemoveEmptyEntries) : [];

    private static int? Int(string? s) =>
        int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i) ? i : null;

    // ------------------------------------------------------------------ Einlesen

    private sealed class RawEvent
    {
        public string Uid = Guid.NewGuid().ToString();
        public string Summary = "";
        public string? Location, Description;
        public Stamp? Start, End, RecurrenceId;
        public TimeSpan? DurationProp;
        public bool AllDay, Cancelled;
        public Dictionary<string, string>? RRule;
        public List<Stamp> ExDates = [], RDates = [];

        public TimeSpan Duration =>
            End is { } e && Start is { } s ? (AllDay ? e.Wall.Date - s.Wall.Date : e.Utc - s.Utc)
            : DurationProp ?? (AllDay ? TimeSpan.FromDays(1) : TimeSpan.Zero);
    }

    private static List<RawEvent> Parse(string ics)
    {
        var list = new List<RawEvent>();
        RawEvent? cur = null;
        var depth = 0;   // Unterkomponenten im VEVENT (VALARM) ueberspringen
        foreach (var line in Lines(ics))
        {
            if (line.Name == "BEGIN")
            {
                if (line.Value == "VEVENT" && cur == null) { cur = new RawEvent(); depth = 0; }
                else if (cur != null) depth++;
                continue;
            }
            if (line.Name == "END")
            {
                if (cur != null && depth > 0) depth--;
                else if (cur != null && line.Value == "VEVENT") { list.Add(cur); cur = null; }
                continue;
            }
            if (cur == null || depth > 0) continue;
            var tzid = line.Params.GetValueOrDefault("TZID");
            switch (line.Name)
            {
                case "UID": cur.Uid = line.Value; break;
                case "SUMMARY": cur.Summary = Unescape(line.Value); break;
                case "LOCATION": cur.Location = NullIfEmpty(Unescape(line.Value)); break;
                case "DESCRIPTION": cur.Description = NullIfEmpty(Unescape(line.Value)); break;
                case "STATUS": cur.Cancelled = line.Value.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase); break;
                case "DTSTART":
                    cur.Start = ParseStamp(line.Value, tzid, out var dateOnly);
                    cur.AllDay = dateOnly || line.Params.GetValueOrDefault("VALUE") == "DATE";
                    break;
                case "DTEND": cur.End = ParseStamp(line.Value, tzid, out _); break;
                case "DURATION": cur.DurationProp = ParseDuration(line.Value); break;
                case "RECURRENCE-ID": cur.RecurrenceId = ParseStamp(line.Value, tzid, out _); break;
                case "RRULE":
                    cur.RRule = line.Value.Split(';', StringSplitOptions.RemoveEmptyEntries)
                        .Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
                        .GroupBy(p => p[0].ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First()[1].ToUpperInvariant());
                    break;
                case "EXDATE":
                case "RDATE":
                    if (line.Params.GetValueOrDefault("VALUE") == "PERIOD") break;
                    foreach (var v in line.Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
                        if (ParseStamp(v, tzid, out _) is { } st) (line.Name == "EXDATE" ? cur.ExDates : cur.RDates).Add(st);
                    break;
            }
        }
        // EXDATE ohne TZID bei Serien mit Zone: in Startzone deuten (haeufig bei Outlook)
        foreach (var e in list)
            if (e.Start is { } s)
                for (var i = 0; i < e.ExDates.Count; i++)
                    if (e.ExDates[i].Zone == null && !e.ExDates[i].DateOnly) e.ExDates[i] = new Stamp(e.ExDates[i].Wall, s.Zone);
                    else if (e.ExDates[i].DateOnly && !e.AllDay) e.ExDates[i] = new Stamp(e.ExDates[i].Wall.Date + s.Wall.TimeOfDay, s.Zone);
        return list;
    }

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    internal readonly record struct Line(string Name, Dictionary<string, string> Params, string Value);

    /// <summary>Zeilen entfalten (Fortsetzung beginnt mit Leerzeichen/Tab) und in Name, Parameter, Wert zerlegen.</summary>
    internal static IEnumerable<Line> Lines(string ics)
    {
        using var reader = new StringReader(ics);
        string? raw;
        var pending = new List<string>();
        while ((raw = reader.ReadLine()) != null)
        {
            if (raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t') && pending.Count > 0) pending[^1] += raw[1..];
            else pending.Add(raw);
            if (pending.Count > 1)
            {
                if (Split(pending[0]) is { } l) yield return l;
                pending.RemoveAt(0);
            }
        }
        foreach (var p in pending)
            if (Split(p) is { } l) yield return l;
    }

    private static Line? Split(string line)
    {
        // Doppelpunkt ausserhalb von Anfuehrungszeichen trennt Name;Parameter vom Wert
        var quoted = false;
        var colon = -1;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == ':' && !quoted) { colon = i; break; }
        }
        if (colon <= 0) return null;
        var head = line[..colon];
        var parts = new List<string>();
        var cur = new StringBuilder();
        quoted = false;
        foreach (var ch in head)
        {
            if (ch == '"') quoted = !quoted;
            else if (ch == ';' && !quoted) { parts.Add(cur.ToString()); cur.Clear(); continue; }
            cur.Append(ch);
        }
        parts.Add(cur.ToString());
        var ps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in parts.Skip(1))
        {
            var kv = p.Split('=', 2);
            if (kv.Length == 2) ps[kv[0].Trim()] = kv[1].Trim().Trim('"');
        }
        return new Line(parts[0].Trim().ToUpperInvariant(), ps, line[(colon + 1)..].Trim());
    }

    internal static string Unescape(string s)
    {
        if (s.IndexOf('\\') < 0) return s;
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length)
            {
                var n = s[++i];
                sb.Append(n is 'n' or 'N' ? '\n' : n);
            }
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ Zeitpunkte

    /// <summary>Wandzeit in einer Zone. Zone null = schwebend (Ortszeit), Utc = mit "Z".</summary>
    internal readonly record struct Stamp(DateTime Wall, TimeZoneInfo? Zone, bool DateOnly = false)
    {
        public DateTime Utc => Zone == null
            ? TimeZoneInfo.ConvertTimeToUtc(Fix(Wall, TimeZoneInfo.Local), TimeZoneInfo.Local)
            : Zone == TimeZoneInfo.Utc ? Wall : TimeZoneInfo.ConvertTimeToUtc(Fix(Wall, Zone), Zone);

        /// <summary>In Ortszeit dieses PCs (ohne Kind, fuer die Anzeige).</summary>
        public DateTime Local => DateOnly || Zone == null ? Wall : DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(Utc, TimeZoneInfo.Local), DateTimeKind.Unspecified);

        /// <summary>Uhrzeiten in der Zeitumstellungsluecke gibt es nicht: eine Stunde weiter.</summary>
        private static DateTime Fix(DateTime t, TimeZoneInfo z) => z.IsInvalidTime(t) ? t.AddHours(1) : t;
    }

    internal static Stamp? ParseStamp(string v, string? tzid, out bool dateOnly)
    {
        v = v.Trim();
        dateOnly = v.Length == 8;
        if (dateOnly)
            return DateTime.TryParseExact(v, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? new Stamp(d, null, true) : null;
        var utc = v.EndsWith('Z');
        if (!DateTime.TryParseExact(v.TrimEnd('Z'), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) return null;
        return new Stamp(t, utc ? TimeZoneInfo.Utc : Zone(tzid));
    }

    private static readonly Dictionary<string, TimeZoneInfo?> Zones = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>TZID in eine Zeitzone; unbekannt = Ortszeit. Versteht IANA, Windows-Namen und Praefixe wie "/mozilla.org/.../Europe/Berlin".</summary>
    internal static TimeZoneInfo? Zone(string? tzid)
    {
        if (string.IsNullOrWhiteSpace(tzid)) return null;
        lock (Zones)
        {
            if (Zones.TryGetValue(tzid, out var cached)) return cached;
            TimeZoneInfo? found = null;
            var parts = tzid.Trim('"', '/').Split('/');
            for (var take = Math.Min(3, parts.Length); take >= 1 && found == null; take--)
            {
                var id = string.Join('/', parts[^take..]);
                try { found = TimeZoneInfo.FindSystemTimeZoneById(id); } catch (Exception) { }
            }
            if (found == null) Log.Write("Kalender: unbekannte Zeitzone " + tzid + ", nehme Ortszeit");
            Zones[tzid] = found;
            return found;
        }
    }

    internal static TimeSpan? ParseDuration(string v)
    {
        // P1W, P1DT2H, PT30M, -PT15M
        var neg = v.StartsWith('-');
        v = v.TrimStart('+', '-');
        if (!v.StartsWith('P')) return null;
        var total = TimeSpan.Zero;
        var num = 0;
        var inTime = false;
        foreach (var ch in v[1..])
        {
            if (char.IsDigit(ch)) { num = num * 10 + (ch - '0'); continue; }
            switch (ch)
            {
                case 'T': inTime = true; break;
                case 'W': total += TimeSpan.FromDays(7 * num); break;
                case 'D': total += TimeSpan.FromDays(num); break;
                case 'H' when inTime: total += TimeSpan.FromHours(num); break;
                case 'M' when inTime: total += TimeSpan.FromMinutes(num); break;
                case 'S' when inTime: total += TimeSpan.FromSeconds(num); break;
                default: return null;
            }
            num = 0;
        }
        return neg ? -total : total;
    }
}
