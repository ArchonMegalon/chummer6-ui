using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;

namespace Chummer.Avalonia;

internal sealed record AmendedRunnerExportCheck(
    int Karma, bool Magician, bool Adept, string? Tradition, int SpellCount, int SustainedDurationCount,
    int PhysicalCm, int PhysicalCmOverflow, int PhysicalCmFilled, int StunCm, int StunCmFilled,
    bool MagicianSpecified, bool AdeptSpecified, bool MagicianValueMalformed, bool AdeptValueMalformed,
    int PortablePhysicalCmFilled, int PortableStunCmFilled, bool PortableCmMatches,
    bool PortableProfileMatches, bool PortableBalancesMatch, bool PortablePayloadMatches)
{
    internal static AmendedRunnerExportCheck Read(string savedPath, string exportPath)
    {
        // Read the actual bytes so a declaration that contradicts the file encoding fails.
        using var savedFile = File.OpenRead(savedPath);
        XElement character = XDocument.Load(savedFile, LoadOptions.PreserveWhitespace).Root
            ?? throw new InvalidDataException("Missing character in the Save As file.");
        if (character.Name != "character")
            throw new InvalidDataException("Unexpected Save As document type.");
        // Absence of an element is a fact about the document, not a crash: the
        // amended rigger runner legitimately carries no <spells> element and no
        // magician/adept markers. Report absence instead of throwing a Null-
        // ReferenceException (controller ask: record what the document holds).
        XElement? karmaElement = character.Element("karma");
        if (karmaElement is null)
            throw new InvalidDataException("Missing karma element in the Save As file.");
        int karma = int.Parse(karmaElement.Value, CultureInfo.InvariantCulture);
        // WIN-012 gen11 hardening (controller 7469922790 item 3): absence of an
        // optional magician/adept marker is a document fact, but a PRESENT value
        // that is not a boolean is a malformed document and must fail closed -
        // bool.TryParse silently mapped "trueOops" onto false.
        XElement? magicianElement = character.Element("magician");
        bool magicianSpecified = magicianElement is not null;
        bool parsedMagician = false;
        bool magicianValueMalformed = magicianSpecified
            && !bool.TryParse(magicianElement.Value, out parsedMagician);
        bool magician = magicianSpecified && parsedMagician;
        XElement? adeptElement = character.Element("adept");
        bool adeptSpecified = adeptElement is not null;
        bool parsedAdept = false;
        bool adeptValueMalformed = adeptSpecified
            && !bool.TryParse(adeptElement.Value, out parsedAdept);
        bool adept = adeptSpecified && parsedAdept;
        if (magicianValueMalformed)
        {
            throw new InvalidDataException("The Save As file carries a malformed <magician> marker (not a boolean).");
        }
        if (adeptValueMalformed)
        {
            throw new InvalidDataException("The Save As file carries a malformed <adept> marker (not a boolean).");
        }
        var spells = character.Element("spells")?.Elements("spell").ToArray() ?? Array.Empty<XElement>();

        using var exportFile = File.OpenRead(exportPath);
        using var export = JsonDocument.Parse(exportFile);
        JsonElement root = export.RootElement;
        JsonElement profile = root.GetProperty("Profile");
        JsonElement native = root.GetProperty("NativeWorkspace");
        XElement embedded = XElement.Parse(native.GetProperty("Payload").GetString()
            ?? throw new InvalidDataException("Missing native character payload."), LoadOptions.PreserveWhitespace);

        int physicalCm = int.TryParse(character.Element("physicalcm")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pCm) ? pCm : -1;
        int physicalCmOverflow = int.TryParse(character.Element("physicalcmoverflow")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pCmO) ? pCmO : -1;
        int physicalCmFilled = int.TryParse(character.Element("physicalcmfilled")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pCmF) ? pCmF : -1;
        int stunCm = int.TryParse(character.Element("stuncm")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sCm) ? sCm : -1;
        int stunCmFilled = int.TryParse(character.Element("stuncmfilled")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sCmF) ? sCmF : -1;
        // WIN-012 gen11 hardening: the portable projection carries the same
        // condition monitors; a projection that disagrees with the saved XML is
        // a broken handoff even when the native payload matches byte-for-byte.
        // An absent projection field reads as its zero/default so documents that
        // never touched a track stay equal (absent == zero in both views).
        JsonElement progressElement = root.GetProperty("Progress");
        int portablePhysicalCmFilled = ReadPortableCounter(progressElement, "PhysicalCmFilled");
        int portableStunCmFilled = ReadPortableCounter(progressElement, "StunCmFilled");
        bool portableCmMatches = portablePhysicalCmFilled == Math.Max(0, physicalCmFilled)
            && portableStunCmFilled == Math.Max(0, stunCmFilled);

        return new(karma, magician, adept, character.Element("tradition")?.Value, spells.Length,
            spells.Count(spell => spell.Element("duration")?.Value == "S"),
            physicalCm, physicalCmOverflow, physicalCmFilled, stunCm, stunCmFilled,
            magicianSpecified, adeptSpecified, magicianValueMalformed, adeptValueMalformed,
            portablePhysicalCmFilled, portableStunCmFilled, portableCmMatches,
            profile.GetProperty("Magician").GetBoolean() == magician && profile.GetProperty("Adept").GetBoolean() == adept,
            root.GetProperty("Summary").GetProperty("Karma").GetInt32() == karma
                && root.GetProperty("Progress").GetProperty("Karma").GetInt32() == karma,
            native.GetProperty("RulesetId").GetString() == "sr5"
                && native.GetProperty("PayloadKind").GetString() == "sr5/chum5-xml"
                && native.GetProperty("SchemaVersion").GetInt32() == 1 && XNode.DeepEquals(character, embedded));
    }

    private static int ReadPortableCounter(JsonElement progress, string name)
    {
        if (!progress.TryGetProperty(name, out JsonElement value))
        {
            return 0;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int count))
        {
            return count;
        }

        throw new InvalidDataException($"The portable progress counter {name} must be an integer.");
    }
}
