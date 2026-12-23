using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CrescentPotBridge.Core;

public sealed record BocchiFarmSnapshot(bool Started = false, bool Finished = false, bool Success = false,
    bool RerollSeen = false, string Detail = "等待本轮Bocchi寻宝日志。", string Error = "",
    int UnreachablePads = 0, string LastUnreachable = "");

/// <summary>Read only new BOCCHI pot messages after this handoff. Never replays historical runs.</summary>
public sealed class BocchiFarmLog(string path)
{
    private static readonly Regex Start = new(@"^Starting the coffer farm for pot FATE (\d+) \(", RegexOptions.CultureInvariant);
    private static readonly Regex Finish = new(@"^Coffer farm for pot FATE (\d+) finished: (.+)\.$", RegexOptions.CultureInvariant);
    private readonly StringBuilder pending = new();
    private long position;
    private DateTime creation;
    private DateTimeOffset armedAt;
    private uint fate;
    private volatile bool armed;
    private bool discardLine;
    private int readFailures;
    public BocchiFarmSnapshot Snapshot { get; private set; } = new();

    public bool Arm(uint fateId, DateTimeOffset now, out string error)
    {
        armed = false; pending.Clear(); discardLine = false; readFailures = 0; Snapshot = new();
        try
        {
            using var stream = Open();
            position = stream.Length; creation = File.GetCreationTimeUtc(path);
            armedAt = DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds()); fate = fateId;
            armed = true; error = ""; return true;
        }
        catch (Exception ex) { error = "无法观察Bocchi本轮完成日志：" + ex.Message; return false; }
    }
    public void Disarm() => armed = false;
    private FileStream Open() => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public BocchiFarmSnapshot Poll()
    {
        if (!armed) return Snapshot;
        try
        {
            using var stream = Open();
            var currentCreation = File.GetCreationTimeUtc(path);
            if (currentCreation != creation || stream.Length < position)
            { position = 0; creation = currentCreation; pending.Clear(); discardLine = false; }
            stream.Position = position;
            // Bound work per poll, including unusually long diagnostic/base64 lines.
            var bytes = new byte[(int)Math.Min(262144, stream.Length - position)];
            var count = stream.Read(bytes); position += count;
            foreach (var b in bytes.AsSpan(0, count))
            {
                if (b == '\n')
                {
                    if (!discardLine) ObserveLine(pending.ToString().TrimEnd('\r'));
                    pending.Clear(); discardLine = false;
                }
                else if (!discardLine)
                {
                    // Relevant messages and timestamps are ASCII; non-ASCII content is not consumed.
                    if (pending.Length >= 4096) { pending.Clear(); discardLine = true; }
                    else pending.Append((char)b);
                }
            }
            readFailures = 0;
        }
        catch (Exception ex)
        {
            // Rotation can briefly leave the current path absent. Allow a short retry window.
            if (++readFailures >= 4) Snapshot = Snapshot with { Error = "读取Bocchi完成日志失败：" + ex.Message };
        }
        return Snapshot;
    }

    private void ObserveLine(string line)
    {
        if (line.StartsWith("\xEF\xBB\xBF", StringComparison.Ordinal)) line = line[3..];
        const string prefix = " [INF] [BOCCHI] [Pots] ";
        if (line.Length <= 30 + prefix.Length || !line.AsSpan(30).StartsWith(prefix, StringComparison.Ordinal) ||
            !DateTimeOffset.TryParseExact(line.AsSpan(0, 30), "yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time) || time < armedAt) return;
        var body = line[(30 + prefix.Length)..];
        var start = Start.Match(body);
        if (start.Success && uint.TryParse(start.Groups[1].Value, out var startId) && startId == fate)
        { Snapshot = new(Started: true, Detail: body); return; }
        if (!Snapshot.Started || Snapshot.Finished) return;
        var finish = Finish.Match(body);
        if (finish.Success)
        {
            if (!uint.TryParse(finish.Groups[1].Value, out var id) || id != fate) return;
            var reason = finish.Groups[2].Value;
            Snapshot = Snapshot with { Finished = true, Success = reason == "coffer opened", Detail = reason };
            return;
        }
        var unreachable = body.StartsWith("Skipping pad <", StringComparison.Ordinal) && body.EndsWith(": could not reach the pad.", StringComparison.Ordinal);
        Snapshot = Snapshot with { Detail = body.Length > 200 ? body[..200] : body,
            RerollSeen = Snapshot.RerollSeen || body.Contains("second-chance pads.", StringComparison.Ordinal),
            UnreachablePads = Snapshot.UnreachablePads + (unreachable ? 1 : 0),
            LastUnreachable = unreachable ? body : Snapshot.LastUnreachable };
    }
}
