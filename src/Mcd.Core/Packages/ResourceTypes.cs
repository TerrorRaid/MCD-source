using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace Mcd.Core.Packages;

/// <summary>What a resource is, in terms that matter for conflicts.</summary>
public enum ResourceClass
{
    Unknown,
    Tuning,        // XML tuning: gameplay behaviour
    SimData,       // binary data that goes with tuning
    CasPart,
    ObjectDefinition,
    CatalogEntry,
    StringTable,
    Image,
    Mesh,
    Animation,
    Other,
}

public sealed record ResourceDescription(Localization.LocText TypeText, ResourceClass Class, string? Name)
{
    public string TypeName => TypeText.ToString();
}

/// <summary>
/// Names for resource types. Only types whose IDs are well established are listed;
/// anything else is shown by ID. XML tuning is recognised from its content rather
/// than its type ID, because every tuning class has its own type ID.
/// </summary>
public static partial class ResourceTypes
{
    private static readonly Dictionary<uint, (string Name, ResourceClass Class)> Known = new()
    {
        [0x034AEECB] = ("rt.cas_part", ResourceClass.CasPart),
        [0x015A1849] = ("rt.mesh_geom", ResourceClass.Mesh),
        [0x01661233] = ("rt.model", ResourceClass.Mesh),
        [0x01D10F34] = ("rt.model_lod", ResourceClass.Mesh),
        [0xC0DB5AE7] = ("rt.object_def", ResourceClass.ObjectDefinition),
        [0x319E4F1D] = ("rt.catalog", ResourceClass.CatalogEntry),
        [0x220557DA] = ("rt.string_table", ResourceClass.StringTable),
        [0x545AC67A] = ("rt.simdata", ResourceClass.SimData),
        [0x62E94D38] = ("rt.combined_tuning", ResourceClass.Tuning),
        [0x03B33DDF] = ("rt.tuning", ResourceClass.Tuning),
        [0xE882D22F] = ("rt.interaction_tuning", ResourceClass.Tuning),
        [0x3453CF95] = ("rt.texture_rle2", ResourceClass.Image),
        [0xBA856C78] = ("rt.texture_rles", ResourceClass.Image),
        [0x00B2D882] = ("rt.texture_dds", ResourceClass.Image),
        [0x2F7D0004] = ("rt.png", ResourceClass.Image),
        [0x3C1AF1F2] = ("rt.cas_thumb", ResourceClass.Image),
        [0x3C2A8647] = ("rt.bb_thumb", ResourceClass.Image),
        [0xD3044521] = ("rt.slot", ResourceClass.Other),
        [0xD382BF57] = ("rt.footprint", ResourceClass.Other),
        [0x03B4C61D] = ("rt.light", ResourceClass.Other),
        [0x6B20C4F3] = ("rt.clip", ResourceClass.Animation),
    };

    public static ResourceClass ClassOf(uint type) =>
        Known.TryGetValue(type, out var k) ? k.Class : ResourceClass.Unknown;

    /// <summary>
    /// Describe a resource. <paramref name="preview"/> is the start of the
    /// decompressed data (may be empty); it is used to recognise XML tuning and
    /// to read tuning / CAS part names.
    /// </summary>
    public static ResourceDescription Describe(ResourceKey key, ReadOnlySpan<byte> preview)
    {
        Known.TryGetValue(key.Type, out var known);
        var typeName = known.Name is null
            ? Localization.LocText.Of("rt.unknown", ("id", $"0x{key.Type:X8}"))
            : Localization.LocText.Of(known.Name);
        var cls = known.Name is null ? ResourceClass.Unknown : known.Class;

        if (LooksLikeXml(preview))
        {
            var (tuningClass, name) = ReadTuningHeader(preview);
            var label = tuningClass is null
                ? Localization.LocText.Of("rt.tuning")
                : Localization.LocText.Of("rt.tuning_class", ("class", Humanize(tuningClass)));
            return new ResourceDescription(label, ResourceClass.Tuning, name);
        }

        if (cls == ResourceClass.CasPart)
            return new ResourceDescription(typeName, cls, TryReadCasPartName(preview));

        return new ResourceDescription(typeName, cls, null);
    }

    public static bool LooksLikeXml(ReadOnlySpan<byte> data)
    {
        int i = 0;
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) i = 3; // BOM
        while (i < data.Length && (data[i] == ' ' || data[i] == '\r' || data[i] == '\n' || data[i] == '\t')) i++;
        return i + 1 < data.Length && data[i] == '<' && (data[i + 1] == '?' || data[i + 1] == 'I' || data[i + 1] == 'M');
    }

    /// <summary>Reads class ("i") and name ("n") from the root &lt;I ...&gt; or &lt;M ...&gt; element.</summary>
    internal static (string? Class, string? Name) ReadTuningHeader(ReadOnlySpan<byte> preview)
    {
        string text = Encoding.UTF8.GetString(preview);
        var m = RootElement().Match(text);
        if (!m.Success) return (null, null);
        string attrs = m.Groups[1].Value;
        string? Attr(string a)
        {
            var am = Regex.Match(attrs, $@"\b{a}=""([^""]*)""");
            return am.Success ? am.Groups[1].Value : null;
        }
        return (Attr("i") ?? (m.Value.StartsWith("<M") ? "module" : null), Attr("n"));
    }

    [GeneratedRegex(@"<[IM]\s([^>]*)>", RegexOptions.CultureInvariant)]
    private static partial Regex RootElement();

    /// <summary>
    /// CAS part layout starts: u32 version, u32 TGI-list offset, u32 preset count,
    /// [presets], then the part name as a big-endian UTF-16 string with a 7-bit
    /// encoded byte-length prefix. We only read the name when there are no presets.
    /// </summary>
    internal static string? TryReadCasPartName(ReadOnlySpan<byte> d)
    {
        try
        {
            if (d.Length < 13) return null;
            uint presets = BinaryPrimitives.ReadUInt32LittleEndian(d[8..]);
            if (presets != 0) return null;
            int p = 12, len = 0, shift = 0;
            while (true)
            {
                if (p >= d.Length || shift > 28) return null;
                byte b = d[p++];
                len |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
            }
            if (len <= 0 || len > 512 || (len & 1) != 0 || p + len > d.Length) return null;
            string s = Encoding.BigEndianUnicode.GetString(d.Slice(p, len));
            foreach (char c in s)
                if (char.IsControl(c)) return null;
            return s;
        }
        catch
        {
            return null;
        }
    }

    private static string Humanize(string tuningClass) => tuningClass.Replace('_', ' ');

    public static Severity SeverityOf(ResourceClass cls) => cls switch
    {
        ResourceClass.Tuning or ResourceClass.SimData => Severity.High,
        ResourceClass.Image => Severity.Low,
        _ => Severity.Medium,
    };
}
