namespace ModIt.Storage;

public sealed record GameRow(long Id, string GameId, string PluginId, string DisplayName, string DefinitionJson, long AddedAt);

public sealed record InstallationRow(long Id, string Uid, long GameId, string RootPath, string RootsJson, string? Store, string? StoreRef, string? GameVersion, long DetectedAt);

public sealed record StoreRow(long Id, string RootPath, string VolumeId);

public sealed record ArchiveRow(long Id, byte[] Sha256, long Size, string FileName, long StoreId, bool Quarantined);

public sealed record ModRow(long Id, string Uid, long GameId, string Name, string? Author, long CreatedAt);

public sealed record ModVersionRow(long Id, long ModId, string Version, string? Metadata);

public sealed record StagingRow(long Id, string Uid, long ModVersionId, long ArchiveId, long StoreId, byte[] PlanHash, string PlanJson, long FileCount, long TotalSize, string State);

public sealed record StagingFileRow(long StagingId, string RootId, string PathKey, string RelPath, long Size, byte[] Xxh128);

public sealed record ProfileRow(long Id, string Uid, long InstallationId, string Name, string Strategy, long CreatedAt, long? LastDeployedAt);

public sealed record ProfileModRow(long ProfileId, long ModId, string ModName, long StagingId, string StagingUid, string Version, bool Enabled, long Priority);

public sealed record DeploymentRow(long Id, long InstallationId, long? ProfileId, string Strategy, string JournalTxnUid, long DeployedAt);

public sealed record DeployedFileRow(string RootId, string PathKey, string RelPath, string Method, long StagingId, byte[] Xxh128, long Size);

public sealed record DeployedDirRow(string RootId, string PathKey, string RelPath);

public sealed record BaselineRow(string RootId, string PathKey, string RelPath, byte[] Sha256, long Size);

/// <summary>Changes to apply to an installation's deployment manifest when a journal transaction commits.</summary>
public sealed class ManifestDelta
{
    public List<DeployedFileRow> AddedFiles { get; } = [];

    public List<(string RootId, string PathKey)> RemovedFiles { get; } = [];

    public List<DeployedDirRow> AddedDirs { get; } = [];

    public List<(string RootId, string PathKey)> RemovedDirs { get; } = [];

    public List<BaselineRow> AddedBaselines { get; } = [];

    public List<(string RootId, string PathKey)> RemovedBaselines { get; } = [];
}
