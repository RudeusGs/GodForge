namespace GodForge.Domain.Enums;

public enum VaultAssetStatus
{
    Active,
    Quarantined,
    Deleted
}

public enum VaultAssetQuarantineStatus
{
    Clean,
    Quarantined,
    Rejected
}

public enum FindingWorkflowStatus
{
    Open,
    InProgress,
    Resolved,
    Ignored,
    FalsePositive,
    Reopened
}
