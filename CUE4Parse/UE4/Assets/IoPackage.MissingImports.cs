using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.UObject;

namespace CUE4Parse.UE4.Assets;

/// <summary>Names imports of packages that aren't in the archives.</summary>
public sealed partial class IoPackage
{
    private sealed partial class RealmData
    {
        /// <summary>Header offset of the imported package names (5.3+, same order as <see cref="ImportedPackageIds"/>); 0 if absent.</summary>
        public int ImportedPackageNamesOffset;
        public string[]? ImportedPackageNames;
    }

    private ResolvedObject? RecoverMissingImport(RealmData realm, int packageIndex, ulong exportHash)
    {
        try
        {
            var names = GetImportedPackageNames(realm);
            if (names == null || packageIndex >= names.Length || string.IsNullOrEmpty(names[packageIndex])) return null;
            var packageName = names[packageIndex];
            var assetName = packageName[(packageName.LastIndexOf('/') + 1)..];

            string? Match(string candidate) => FPackageId.FromName(candidate).id == exportHash ? candidate : null;
            var path = Match(assetName) ?? Match($"{assetName}_C") ?? Match($"Default__{assetName}_C");
            if (path == null)
            {
                // A member of the asset's class (a function or property): "Class_C/Member".
                foreach (var entry in realm.NameMap)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    if ((path = Match($"{assetName}_C/{entry.Name}")) != null) break;
                }
            }
            if (path == null) return null;

            ResolvedObject current = new ResolvedRecoveredObject(packageName, null, this);
            foreach (var segment in path.Split('/'))
                current = new ResolvedRecoveredObject(segment, current, this);
            return current;
        }
        catch (Exception)
        {
            return null; // best effort: an unresolved import stays unresolved
        }
    }

    private string[]? GetImportedPackageNames(RealmData realm)
    {
        if (realm.ImportedPackageNames != null || realm.ImportedPackageNamesOffset <= 0) return realm.ImportedPackageNames;
        var ar = realm.Archive;
        var saved = ar.Position;
        try
        {
            ar.Position = realm.ImportedPackageNamesOffset;
            var batch = FNameEntrySerialized.LoadNameBatch(ar);
            var result = new string[batch.Length];
            for (var i = 0; i < batch.Length; i++)
            {
                var number = ar.Read<int>();
                result[i] = number > 0 ? $"{batch[i].Name}_{number - 1}" : batch[i].Name ?? string.Empty;
            }
            return realm.ImportedPackageNames = result;
        }
        finally
        {
            ar.Position = saved;
        }
    }

    /// <summary>An import of a package that isn't in the archives: only its path is known.</summary>
    private class ResolvedRecoveredObject(string name, ResolvedObject? outer, IoPackage package) : ResolvedObject(package)
    {
        public override FName Name => new(name);
        public override ResolvedObject? Outer => outer;
        public override Lazy<UObject>? Object => null;
    }
}
