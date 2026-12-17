export interface RepositoryDto {
  id: string
  projectId: string
  mode: string
  provider: string
  cloneUrl: string
  sshCloneUrl?: string | null
  hostedName?: string | null
  provisionGeneration?: number
  defaultBranch: string
  status: string
  autoAnalyzeEnabled: boolean
  currentCommitHash?: string | null
  repositorySizeBytes?: number | null
  lastSyncedAt?: string | null
  lastErrorCode?: string | null
  accessRequestedAt?: string | null
  accessReconciledAt?: string | null
  accessErrorCode?: string | null
  accessGeneration?: number
  accessConfirmedGeneration?: number
  webhookConfirmedAt?: string | null
  historyBackfillStatus?: string
  historyIsComplete?: boolean
  historyIngestedCommitCount?: number
}

export interface GitIdentityStatusDto {
  automaticProvisioningEnabled: boolean
  status: 'NotProvisioned' | 'Pending' | 'Provisioning' | 'Ready' | 'Failed' | 'Conflict' | 'Suspended' | 'Revoked' | string
  source?: 'Automatic' | 'ManualLegacy' | string | null
  username?: string | null
  providerUrl?: string | null
  lastErrorCode?: string | null
  verifiedAt?: string | null
  updatedAt?: string | null
  canRetryProvisioning: boolean
}

export interface GitSshKeyDto {
  id: number
  title: string
  fingerprint: string
  keyType: string
  createdAt: string
}

export interface GitCredentialsDto {
  username: string
  password: string
}

export interface RecoverHostedRepositoryResult {
  outcome: 'Recovering' | 'ConfirmedNotCreated' | string
  jobId?: string | null
}

export interface RepositoryBranch {
  name: string
  commitSha: string
  isDefault: boolean
  isProtected: boolean
}

export interface RepositoryCommit {
  sha: string
  shortSha: string
  message: string
  author: string
  timestamp: string
  parentShas: string[]
  treeSha: string
  authorEmail: string
  authorUsername?: string | null
}

export interface RepositoryTreeEntry {
  name: string
  path: string
  type: string
  size: number
  sha: string
}

export interface RepositoryTree {
  commitSha: string
  entries: RepositoryTreeEntry[]
}

export interface RepositoryBlob {
  commitSha: string
  path: string
  content: string
  size: number
}
