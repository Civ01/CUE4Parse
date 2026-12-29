using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.VirtualFileSystem;

namespace CUE4Parse.FileProvider.Vfs;

/// <summary>
/// Hard package import graph of every mounted IoStore container, built in a single pass over the
/// container headers (no package is loaded). Covers game, engine and plugin content; native
/// <c>/Script</c> imports and soft references are not part of container store entries.
/// </summary>
public sealed class PackageRefIndex
{
    private static readonly FPackageId[] Empty = [];

    private readonly Dictionary<FPackageId, FPackageId[]> _dependencies;
    private readonly Dictionary<FPackageId, List<FPackageId>> _referencers;
    private readonly IReadOnlyDictionary<FPackageId, GameFile> _files;
    private readonly Dictionary<FPackageId, GameFile[]> _copies;

    /// <summary>Number of packages that have a store entry.</summary>
    public int PackageCount => _dependencies.Count;

    /// <summary>Containers with packages whose header can't be read: what those packages import isn't known.</summary>
    public IReadOnlyList<(string Name, string Reason)> SkippedContainers { get; }

    private PackageRefIndex(Dictionary<FPackageId, FPackageId[]> dependencies, IReadOnlyDictionary<FPackageId, GameFile> files, Dictionary<FPackageId, GameFile[]> copies,
        IReadOnlyList<(string, string)> skipped)
    {
        SkippedContainers = skipped;
        _dependencies = dependencies;
        _files = files;
        _copies = copies;
        _referencers = new Dictionary<FPackageId, List<FPackageId>>(dependencies.Count);

        foreach (var (package, imports) in dependencies)
        {
            foreach (var imported in imports)
            {
                if (!_referencers.TryGetValue(imported, out var list))
                    _referencers[imported] = list = [];
                list.Add(package);
            }
        }
    }

    /// <summary>
    /// Builds the index from the mounted readers. <paramref name="activeFiles"/> is the provider's package-id → file map.
    /// When a package is stored in several containers, the entry of the one Unreal reads wins: the highest order, and for
    /// the same order the container mounted last. It mounts them by name from Z to A, so that's the first name
    /// (<c>FPakPlatformFile::MountAllPakFiles</c>, <c>FFileIoStore::Mount</c>; the same in 4.27 and 5.6).
    /// </summary>
    public static PackageRefIndex Build(IEnumerable<IAesVfsReader> readers, IReadOnlyDictionary<FPackageId, GameFile> activeFiles)
    {
        var dependencies = new Dictionary<FPackageId, FPackageId[]>();
        var optional = new Dictionary<FPackageId, FPackageId[]>();
        var several = new HashSet<FPackageId>();

        var skipped = new List<(string, string)>();
        var ordered = readers.OfType<IoStoreReader>().Where(HasHeader)
            .OrderByDescending(r => r.ReadOrder).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var reader in ordered)
        {
            var header = reader.ContainerHeader!;
            var count = Math.Min(header.PackageIds?.Length ?? 0, header.StoreEntries?.Length ?? 0);
            for (var i = 0; i < count; i++)
            {
                var id = header.PackageIds![i];
                if (!dependencies.TryAdd(id, header.StoreEntries![i].ImportedPackages ?? Empty))
                    several.Add(id);
            }

            // Optional segments (editor-only data split from the package) import on behalf of the same package.
            var optionalCount = Math.Min(header.OptionalSegmentPackageIds?.Length ?? 0, header.OptionalSegmentStoreEntries?.Length ?? 0);
            for (var i = 0; i < optionalCount; i++)
            {
                var imports = header.OptionalSegmentStoreEntries![i].ImportedPackages;
                if (imports is { Length: > 0 })
                    optional.TryAdd(header.OptionalSegmentPackageIds![i], imports);
            }
        }

        foreach (var (id, imports) in optional)
        {
            if (!dependencies.TryGetValue(id, out var existing) || existing.Length == 0)
            {
                dependencies[id] = imports;
                continue;
            }

            var merged = new HashSet<FPackageId>(existing);
            merged.UnionWith(imports);
            dependencies[id] = [.. merged];
        }

        var copies = new Dictionary<FPackageId, GameFile[]>(several.Count);
        foreach (var id in several)
        {
            var files = ordered.Select(r => r.PackageIdIndex.GetValueOrDefault(id)).OfType<GameFile>().ToArray();
            if (files.Length > 1) copies[id] = files;
        }

        return new PackageRefIndex(dependencies, activeFiles, copies, skipped);

        // One damaged container mustn't take the others with it.
        bool HasHeader(IoStoreReader reader)
        {
            var reason = "it has no container header";
            try
            {
                if (reader.ContainerHeader != null) return true;
            }
            catch (Exception e)
            {
                reason = e.GetBaseException().Message;
            }
            if (reader.PackageIdIndex.Count > 0) skipped.Add((reader.Name, reason));
            return false;
        }
    }

    /// <summary>Package id of an IoStore package file, without loading it.</summary>
    public static bool TryGetPackageId(GameFile file, out FPackageId id)
    {
        if (file is FIoStoreEntry { IsPackageData: true } entry)
        {
            id = entry.ChunkId.AsPackageId();
            return true;
        }

        id = default;
        return false;
    }

    /// <summary>Whether the package has a store entry in a mounted container.</summary>
    public bool Contains(FPackageId id) => _dependencies.ContainsKey(id);

    /// <summary>Packages that <paramref name="id"/> hard-imports. May include ids that aren't mounted.</summary>
    public IReadOnlyList<FPackageId> GetDependencies(FPackageId id) =>
        _dependencies.TryGetValue(id, out var deps) ? deps : Empty;

    /// <summary>Packages that hard-import <paramref name="id"/>.</summary>
    public IReadOnlyList<FPackageId> GetReferencers(FPackageId id) =>
        _referencers.TryGetValue(id, out var refs) ? refs : Empty;

    /// <summary>
    /// All files of a package that's stored in several containers, the one Unreal reads first. Empty if there's only one.
    /// </summary>
    public IReadOnlyList<GameFile> GetCopies(FPackageId id) => _copies.TryGetValue(id, out var copies) ? copies : [];

    /// <summary>The file of a package, of several copies the one Unreal reads.</summary>
    public bool TryGetFile(FPackageId id, [MaybeNullWhen(false)] out GameFile file)
    {
        if (!_copies.TryGetValue(id, out var copies)) return _files.TryGetValue(id, out file);
        file = copies[0];
        return true;
    }
}
