using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Chummer.Contracts.Session;
using Chummer.Contracts.Characters;

namespace Chummer.Presentation.Overview;

public sealed record Sr5LocalPlayPending(string OwnerId, string CharacterId, string OperationId,
    string RequestJson, string RequestSha256, DateTimeOffset CreatedAtUtc)
{
    // Core's reviewed canonical digest is distinct from the raw RequestJson checksum.
    // Omission preserves the exact serialization of existing pending/completed records.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PayloadDigest { get; init; }

    // Existing optional digest binds new reviewed ammunition; old pending records
    // retain their original recovery path and exact serialized representation.
    internal bool HasReviewedAmmunition5706() => PayloadDigest is not null && Request().Events.Single().EventType is
        SessionPlayEventTypes.WeaponFire or SessionPlayEventTypes.WeaponReload or SessionPlayEventTypes.WeaponUnload;

    internal bool MatchesMechanicalResult(SessionPlayOperationResult result)
        => !string.IsNullOrWhiteSpace(PayloadDigest) && result.OperationId == OperationId
            && result.PayloadDigest == PayloadDigest
            && (result.Failure?.OperationId is not { } failedId || failedId == OperationId);

    internal bool MatchesMechanicalLookup(SessionPlayOperationLookup? lookup)
        => !string.IsNullOrWhiteSpace(PayloadDigest) && lookup is not null
            && lookup.OperationId == OperationId && lookup.PayloadDigest == PayloadDigest
            && (lookup.Status switch
            {
                SessionPlayLookupStatus.Completed => lookup.Result is { } result && MatchesMechanicalResult(result),
                SessionPlayLookupStatus.NotFound or SessionPlayLookupStatus.PreparedOnly => lookup.Result is null,
                _ => false
            });

    public string? InitiativeSummary()
    {
        var e = Request().Events.Single();
        if (e.EventType != SessionPlayEventTypes.InitiativeRoll) return null;
        string mode = e.Payload.TryGetValue("mode", out var selected)
            ? CharacterInitiativeModes.TryParse(selected.StringValue, out var parsed) ? CharacterInitiativeModes.Label(parsed) : "Unavailable mode"
            : CharacterInitiativeModes.Label(CharacterInitiativeMode.Physical);
        return mode + " · Saved dice: " + string.Join(", ", e.Payload["dice"].Items!.Select(d => d.IntegerValue));
    }

    public SessionPatchRequest Request()
    {
        if (RequestJson is null || RequestJson.Length > 65536 || RequestSha256 != Sr5LocalPlayJournal.Hash(RequestJson))
            throw new InvalidDataException("Saved local play request is unavailable.");
        var request = JsonSerializer.Deserialize<SessionPatchRequest>(RequestJson)
            ?? throw new InvalidDataException("Saved local play request is unavailable.");
        if (request.OperationId != OperationId || request.BaseCharacterVersion is null
            || request.BaseCharacterVersion.CharacterId != CharacterId
            || request.Events is not [{ Payload: not null } entry] || entry.ActorId != OwnerId
            || entry.OverlayId != request.OverlayId || entry.BaseCharacterVersion != request.BaseCharacterVersion)
            throw new InvalidDataException("Saved local play request has a different binding.");
        return request;
    }
}

internal sealed record Sr5LocalPlayCompleted(string OperationId, string RequestSha256,
    SessionPlayOperationResult Result, string ResultSha256);

/// <summary>Private append-only client requests. No credentials, owner epochs, eviction or new IDs on recovery.</summary>
public sealed class Sr5LocalPlayJournal(string directory)
{
    private const int MaxRecord = 9 * 1024 * 1024; // Core result plus native identity/checksum envelope
    private readonly string _root = Path.GetFullPath(directory);
    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    public Sr5LocalPlayPending? ReadPending(string owner, string character)
        => Locked(owner, character, (folder, exists) => exists ? ReadPendingCore(folder, owner, character) : null);

    public Sr5LocalPlayPending Prepare(string owner, string character, SessionPatchRequest request, string? payloadDigest = null)
        => Locked(owner, character, (folder, exists) =>
        {
            if (exists && ReadPendingCore(folder, owner, character) is not null)
                throw new InvalidOperationException("Recover the saved original play request first.");
            if ((request.Events.Single().EventType is SessionPlayEventTypes.MagicCapabilitiesAdopt or SessionPlayEventTypes.IndirectCastingAdopt or SessionPlayEventTypes.ElementalFollowup or SessionPlayConditionCommand5412.EventType or SessionPlayAiDamageCommand.EventType))
            {
                var normalized = request.Events.Select(e => e with { Payload = e.Payload.OrderBy(p => p.Key, StringComparer.Ordinal)
                    .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal) }).ToArray();
                payloadDigest = Chummer.Application.Session.SessionPlayEncoding.OperationDigest("apply", request.OverlayId,
                    request.BaseCharacterVersion, normalized, null);
            }
            if (request.Events.Any(e => e.EventType is SessionPlayEventTypes.SustainingApply or SessionPlayEventTypes.SustainingEnd
                    or SessionPlayEventTypes.SpellCast or SessionPlayEventTypes.IndirectSpellCast or SessionPlayEventTypes.ComplexFormThread or SessionPlayEventTypes.MagicCapabilitiesAdopt or SessionPlayEventTypes.IndirectCastingAdopt or SessionPlayEventTypes.ElementalFollowup or SessionPlayConditionCommand5412.EventType or SessionPlayAiDamageCommand.EventType)
                && string.IsNullOrWhiteSpace(payloadDigest))
                throw new InvalidDataException("A reviewed Core digest is required for a new mechanical request.");
            EnsureCapacity();
            if (exists && (Directory.EnumerateFiles(folder, "*.intent.json").Count() >= 1024
                || Directory.EnumerateFiles(folder).Sum(f => new FileInfo(f).Length) > 64L * 1024 * 1024 - MaxRecord - 131072))
                throw new IOException("The retained play history is full.");
            var pending = new Sr5LocalPlayPending(owner, character, request.OperationId ?? "",
                JsonSerializer.Serialize(request), "", DateTimeOffset.UtcNow);
            pending = pending with { RequestSha256 = Hash(pending.RequestJson), PayloadDigest = payloadDigest };
            pending.Request();
            var path = Path.Combine(folder, Id(pending.OperationId) + ".intent.json");
            using var firstWrite = exists ? null : CreateCharacterScope(folder);
            WriteNew(path, pending);
            return pending;
        });

    public void Complete(Sr5LocalPlayPending pending, SessionPlayOperationResult result)
        => Locked(pending.OwnerId, pending.CharacterId, (folder, exists) =>
        {
            if (!exists) throw new FileNotFoundException("The original play request is missing.");
            var retained = Read<Sr5LocalPlayPending>(Path.Combine(folder, Id(pending.OperationId) + ".intent.json"));
            if (retained != pending || result.OperationId != pending.OperationId)
                throw new InvalidDataException("The original play identity changed.");
            ValidateResult(pending, result, requireReviewedMechanicalBinding: true);
            var completed = new Sr5LocalPlayCompleted(pending.OperationId, pending.RequestSha256, result,
                Hash(JsonSerializer.Serialize(result)));
            var path = Path.Combine(folder, Id(pending.OperationId) + ".result.json");
            if (!File.Exists(path)) WriteNew(path, completed);
            else if (JsonSerializer.Serialize(Read<Sr5LocalPlayCompleted>(path)) != JsonSerializer.Serialize(completed))
                throw new InvalidDataException("The original play outcome changed.");
            return true;
        });

    private static Sr5LocalPlayPending? ReadPendingCore(string folder, string owner, string character)
    {
        Sr5LocalPlayPending? found = null;
        foreach (var path in Directory.EnumerateFiles(folder, "*.intent.json"))
        {
            var p = Read<Sr5LocalPlayPending>(path);
            if (p.OwnerId != owner || p.CharacterId != character || string.IsNullOrEmpty(p.OperationId)
                || Path.GetFileName(path) != Id(p.OperationId) + ".intent.json")
                throw new InvalidDataException("The private play journal has a different owner binding.");
            p.Request();
            var resultPath = Path.Combine(folder, Id(p.OperationId) + ".result.json");
            if (File.Exists(resultPath))
            {
                var completed = Read<Sr5LocalPlayCompleted>(resultPath);
                if (completed.Result is null || completed.OperationId != p.OperationId || completed.RequestSha256 != p.RequestSha256
                    || completed.ResultSha256 != Hash(JsonSerializer.Serialize(completed.Result)))
                    throw new InvalidDataException("The saved play outcome is unavailable.");
                // Existing terminal records remain readable; old pending records cannot gain a reviewed binding.
                ValidateResult(p, completed.Result, requireReviewedMechanicalBinding: false);
                continue;
            }
            if (found is not null) throw new InvalidDataException("Several original requests need recovery.");
            found = p;
        }
        return found;
    }

    private static void ValidateResult(Sr5LocalPlayPending pending, SessionPlayOperationResult result,
        bool requireReviewedMechanicalBinding)
    {
        var request = pending.Request();
        if (result.OperationId != pending.OperationId || (result.Failure is null && result.Snapshot is null)
            || (result.Snapshot is { } snapshot && (snapshot.OverlayId != request.OverlayId
                || snapshot.BaseCharacterVersion != request.BaseCharacterVersion)))
            throw new InvalidDataException("The original play result has a different binding.");
        var requested = request.Events.Single();
        bool reviewedAmmunition = pending.HasReviewedAmmunition5706();
        if ((requested.EventType is SessionPlayEventTypes.SustainingApply or SessionPlayEventTypes.SustainingEnd or SessionPlayEventTypes.SpellCast or SessionPlayEventTypes.IndirectSpellCast or SessionPlayEventTypes.ComplexFormThread or SessionPlayEventTypes.MagicCapabilitiesAdopt or SessionPlayEventTypes.IndirectCastingAdopt or SessionPlayEventTypes.ElementalFollowup or SessionPlayConditionCommand5412.EventType or SessionPlayAiDamageCommand.EventType || reviewedAmmunition)
            && (requireReviewedMechanicalBinding || pending.PayloadDigest is not null)
            && !pending.MatchesMechanicalResult(result))
            throw new InvalidDataException("The original mechanical result has a different reviewed binding.");
        if (result.Failure is null && (requested.EventType is SessionPlayEventTypes.InitiativeRoll or SessionPlayEventTypes.InitiativeCapabilitiesAdopt
            or SessionPlayEventTypes.SustainingApply or SessionPlayEventTypes.SustainingEnd or SessionPlayEventTypes.SpellCast or SessionPlayEventTypes.IndirectSpellCast or SessionPlayEventTypes.ComplexFormThread or SessionPlayEventTypes.MagicCapabilitiesAdopt or SessionPlayEventTypes.IndirectCastingAdopt or SessionPlayEventTypes.ElementalFollowup or SessionPlayConditionCommand5412.EventType or SessionPlayAiDamageCommand.EventType || reviewedAmmunition))
        {
            if (result.Snapshot?.Play?.History is not { } history || history.Any(e => e is null))
                throw new InvalidDataException("The saved play history is unavailable.");
            var accepted = history.Where(e => e.EventId == requested.EventId).ToArray();
            if (accepted is not [{ Payload: not null } original] || original.EventType != requested.EventType
                || original.Payload.Count != requested.Payload.Count
                || requested.Payload.Any(pair => !original.Payload.TryGetValue(pair.Key, out var value)
                    || JsonSerializer.Serialize(value) != JsonSerializer.Serialize(pair.Value))
                || ((requested.EventType is SessionPlayEventTypes.InitiativeCapabilitiesAdopt or SessionPlayEventTypes.SustainingApply or SessionPlayEventTypes.SustainingEnd or SessionPlayEventTypes.SpellCast or SessionPlayEventTypes.IndirectSpellCast or SessionPlayEventTypes.ComplexFormThread or SessionPlayEventTypes.MagicCapabilitiesAdopt or SessionPlayEventTypes.IndirectCastingAdopt or SessionPlayEventTypes.ElementalFollowup or SessionPlayConditionCommand5412.EventType or SessionPlayAiDamageCommand.EventType || reviewedAmmunition)
                    && JsonSerializer.Serialize(original) != JsonSerializer.Serialize(requested)))
                throw new InvalidDataException("The original reviewed action changed.");
        }
    }

    private T Locked<T>(string owner, string character, Func<string, bool, T> action)
    {
        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(character)) throw new InvalidDataException("A private play owner is required.");
        NoLinks(_root);
        CreatePrivate(_root);
        PrivateMode(_root);
        var storeLock = Path.Combine(_root, "store.lock");
        NoLinks(storeLock);
        using var capacityGate = new FileStream(storeLock, Options(FileMode.OpenOrCreate));
        // Length-prefixing prevents ambiguous owner/character concatenation; only a digest becomes a path.
        var folder = Path.Combine(_root, Hash(owner.Length + ":" + owner + character.Length + ":" + character));
        NoLinks(folder);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(folder); }
        catch (FileNotFoundException) { return action(folder, false); }
        if (!attributes.HasFlag(FileAttributes.Directory)) throw new IOException("The play history path is not a directory.");
        using var gate = LockCharacterScope(folder);
        return action(folder, true);
    }

    private FileStream CreateCharacterScope(string folder)
    {
        if (Directory.EnumerateDirectories(_root).Take(1024).Count() >= 1024)
            throw new IOException("The private play store is full.");
        CreatePrivate(folder);
        return LockCharacterScope(folder);
    }

    private static FileStream LockCharacterScope(string folder)
    {
        PrivateMode(folder);
        var lockPath = Path.Combine(folder, "writer.lock");
        NoLinks(lockPath);
        return new FileStream(lockPath, Options(FileMode.OpenOrCreate));
    }

    private void EnsureCapacity()
    {
        long bytes = 0;
        foreach (var retained in Directory.EnumerateDirectories(_root))
        {
            NoLinks(retained);
            foreach (var file in Directory.EnumerateFiles(retained))
            {
                NoLinks(file);
                bytes = checked(bytes + new FileInfo(file).Length);
                if (file.EndsWith(".intent.json", StringComparison.Ordinal)
                    && !File.Exists(file[..^".intent.json".Length] + ".result.json")) bytes = checked(bytes + MaxRecord);
                if (bytes > 512L * 1024 * 1024 - MaxRecord - 131072) throw new IOException("The private play store is full.");
            }
        }
    }

    private static string Id(string id) => Guid.TryParseExact(id, "N", out _) ? id : throw new InvalidDataException("The original operation ID is unavailable.");
    private static T Read<T>(string path)
    {
        NoLinks(path);
        PrivateMode(path);
        var info = new FileInfo(path);
        if (info.Length > MaxRecord) throw new InvalidDataException("The private play record is too large.");
        return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) ?? throw new InvalidDataException("The private play record is unavailable.");
    }
    private static void WriteNew<T>(string path, T value)
    {
        NoLinks(path);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        if (bytes.Length > MaxRecord) throw new InvalidDataException("The private play record is too large.");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temp, Options(FileMode.CreateNew))) { stream.Write(bytes); stream.Flush(true); }
        File.Move(temp, path, false); // Keep uncertain/only copies; never overwrite an intent or outcome.
    }
    private static FileStreamOptions Options(FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.ReadWrite, Share = FileShare.None, Options = FileOptions.WriteThrough };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return options;
    }
    private static void CreatePrivate(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
    private static void PrivateMode(string path)
    {
        if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) &
            (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
             UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
            throw new IOException("The private play path has unsafe permissions.");
    }
    private static void NoLinks(string path)
    {
        for (var entry = new FileInfo(Path.GetFullPath(path)); entry is not null;)
        {
            if (entry.LinkTarget is not null || (entry.Exists && (entry.Attributes & FileAttributes.ReparsePoint) != 0))
                throw new IOException("The private play path is unavailable.");
            if (entry.Directory is not { } parent) break;
            // FileInfo works for link/attribute inspection of directory paths too.
            entry = new FileInfo(parent.FullName);
        }
    }
}
