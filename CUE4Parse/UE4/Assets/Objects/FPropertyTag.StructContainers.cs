using CUE4Parse.MappingsProvider;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Assets.Readers;
using CUE4Parse.UE4.Objects.UObject;

namespace CUE4Parse.UE4.Assets.Objects;

internal static class StructContainers
{
    /// <summary>
    /// From 4.25 to 5.3 a map's or set's tag says that it holds structs, but not which. One that couldn't be read because of that is read again with
    /// the type its class declares (Blueprint classes before 4.25 keep that elsewhere). What can be read without it isn't touched.
    /// </summary>
    public static void ReadWithDeclaredType(this FPropertyTag tag, FAssetArchive Ar, ResolvedObject? ownerClass)
    {
        if (tag.Tag != null || ownerClass == null || tag.TagData is not { Type: "MapProperty" or "SetProperty" } data) return;
        if (!(data.InnerType == "StructProperty" && data.InnerTypeData == null || data.ValueType == "StructProperty" && data.ValueTypeData == null)) return;

        var end = Ar.Position;
        try
        {
            if (ownerClass.Object?.Value is not UStruct owner) return;
            var declared = owner is UScriptClass ? Ar.Owner?.Mappings?.Types.GetValueOrDefault(owner.Name) : new SerializedStruct(Ar.Owner?.Mappings, owner);
            for (; declared != null; declared = declared.Super.Value)
            {
                if (declared.Properties.Values.FirstOrDefault(p => p.Name == tag.Name.Text) is not { } property) continue;
                var type = new FPropertyTagData(property.MappingType) { Name = data.Name };
                if (type.Type != data.Type) return;
                Ar.Position = end - tag.Size;
                tag.Tag = FPropertyTagType.ReadPropertyTagType(Ar, data.Type, type, ReadType.NORMAL, tag.Size);
                if (Ar.Position != end) tag.Tag = null;
                else tag.TagData = type;
                return;
            }
        }
        catch (Exception e)
        {
            Log.Debug(e, "Couldn't read {Property} with the type its class declares", tag.Name.Text);
        }
        finally
        {
            Ar.Position = end;
        }
    }
}
