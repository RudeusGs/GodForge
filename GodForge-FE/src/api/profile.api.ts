import axiosClient from './axiosClient';
import type { ApiResponse } from './api.models';

export interface ProfileSocialLink {
    label: string;
    url: string;
}

export interface ProfileOrganizationSummary {
    id: string;
    name: string;
    slug: string;
}

export interface ProfileProjectCard {
    id: string;
    organizationId: string;
    organizationName: string;
    name: string;
    slug: string;
    description?: string | null;
    godotVersion: string;
    visibility: string;
    status: string;
    starsCount: number;
    isStarredByViewer: boolean;
    updatedAt: string;
    memberRole?: string | null;
    hasContributed?: boolean;
}

export interface ProfileRepositoryCard {
    id: string;
    projectId: string;
    organizationId: string;
    organizationName: string;
    projectName: string;
    name: string;
    mode: string;
    provider: string;
    defaultBranch: string;
    status: string;
    historyBackfillStatus: string;
    historyIsComplete: boolean;
    commitCount: number;
    userCommitCount: number;
    starsCount: number;
    isStarredByViewer: boolean;
    lastSyncedAt?: string | null;
    updatedAt: string;
}

export interface ProfilePinItem {
    kind: 'project' | 'repository';
    order: number;
    project?: ProfileProjectCard | null;
    repository?: ProfileRepositoryCard | null;
}

export interface ProfilePinInput {
    kind: 'project' | 'repository';
    resourceId: string;
}

export interface ProfileUserSummary {
    userId: string;
    username?: string | null;
    displayName: string;
    avatarUrl?: string | null;
    bio?: string | null;
    companyName?: string | null;
    location?: string | null;
    isFollowedByViewer: boolean;
    followedAt: string;
}

export interface ProfileStarItem {
    kind: 'project' | 'repository';
    starredAt: string;
    project?: ProfileProjectCard | null;
    repository?: ProfileRepositoryCard | null;
}

export interface ProfilePagedResult<T> {
    items: T[];
    page: number;
    pageSize: number;
    totalCount: number;
    hasMore: boolean;
}

export interface UserProfile {
    userId: string;
    username?: string | null;
    displayName: string;
    email?: string | null;
    avatarUrl?: string | null;
    bio?: string | null;
    companyName?: string | null;
    location?: string | null;
    websiteUrl?: string | null;
    socialLinks: ProfileSocialLink[];
    statusEmoji?: string | null;
    statusMessage?: string | null;
    timezone?: string | null;
    locale?: string | null;
    profileVisibility: 'public' | 'authenticated' | 'private' | string;
    showPrivateContributions: boolean;
    createdAt: string;
    followersCount: number;
    followingCount: number;
    starredProjectsCount: number;
    projectsCount: number;
    repositoriesCount: number;
    isFollowedByViewer: boolean;
    isOwner: boolean;
    readmeMarkdown?: string | null;
    readmeVersion: number;
    pinnedItems: ProfilePinItem[];
    pinnedProjects: ProfileProjectCard[];
    projects: ProfileProjectCard[];
    organizations: ProfileOrganizationSummary[];
    redirectedFromUsername?: string | null;
}

export interface UsernameAvailability {
    username: string;
    available: boolean;
    reasonCode?: string | null;
}

export interface ContributionDay {
    date: string;
    count: number;
    level: 0 | 1 | 2 | 3 | 4;
}

export interface ContributionTimelineItem {
    date: string;
    month: string;
    category: 'git' | 'godforge' | string;
    contributionType: string;
    count: number;
    projectId?: string | null;
    organizationId?: string | null;
    repositoryId?: string | null;
    projectName?: string | null;
    repositoryName?: string | null;
    isPrivateAnonymous: boolean;
}

export interface ContributionMonthGroup {
    month: string;
    totalCount: number;
    items: ContributionTimelineItem[];
}

export interface ContributionTimelinePage {
    groups: ContributionMonthGroup[];
    totalItems: number;
    nextCursor?: string | null;
    hasMore: boolean;
}

export interface ContributedRepositorySummary {
    repositoryId: string;
    projectId: string;
    organizationId: string;
    organizationName: string;
    projectName: string;
    repositoryName: string;
    commitCount: number;
}

export interface RadarAxis {
    key: 'commits' | 'pull_requests' | 'issues' | 'code_reviews' | string;
    supported: boolean;
    count?: number | null;
    percentage?: number | null;
}

export interface ContributionActivityOverview {
    repositories: ContributedRepositorySummary[];
    totalAuthorizedRepositories: number;
    privateContributionsCount: number;
    radarAxes: RadarAxis[];
}

export interface ContributionMonthTotal {
    month: string;
    count: number;
}

export interface ContributionWeekdayTotal {
    dayOfWeek: number;
    count: number;
}

export interface ContributionStatistics {
    activeDays: number;
    currentStreak: number;
    longestStreak: number;
    monthlyContributions: ContributionMonthTotal[];
    weekdayDistribution: ContributionWeekdayTotal[];
    mostActiveMonth?: string | null;
    contributedRepositoriesCount: number;
    contributedProjectsCount: number;
}

export interface DeveloperInsights {
    totalUserInitiatedActions: number;
    analysesTriggered: number;
    findingsResolved: number;
    reviewCommentsCreated: number;
    reportsExported: number;
    assetsUploaded: number;
    projectsCreated: number;
}

export interface HistorySyncSummary {
    totalRepositories: number;
    completedRepositories: number;
    partialRepositories: number;
    pendingRepositories: number;
}

export interface ContributionCalendar {
    rangeMode: 'last_12_months' | 'year' | string;
    year?: number | null;
    startDate: string;
    endDate: string;
    timezone: string;
    availableYears: number[];
    totalContributions: number;
    currentStreak: number;
    longestStreak: number;
    days: ContributionDay[];
    statistics: ContributionStatistics;
    activityOverview: ContributionActivityOverview;
    developerInsights: DeveloperInsights;
    historySync: HistorySyncSummary;
    recentActivity: ContributionTimelineItem[];
}

export interface UpdateProfilePayload {
    displayName?: string | null;
    bio?: string | null;
    companyName?: string | null;
    location?: string | null;
    websiteUrl?: string | null;
    socialLinks?: ProfileSocialLink[];
    statusEmoji?: string | null;
    statusMessage?: string | null;
    timezone?: string | null;
    locale?: string | null;
    profileVisibility?: 'public' | 'authenticated' | 'private';
    showPrivateContributions?: boolean;
}

export interface ProfileProjectsParams {
    page?: number;
    pageSize?: number;
    q?: string;
    sort?: 'updated' | 'name' | 'stars';
    ownership?: 'all' | 'owned' | 'contributed';
    status?: 'all' | 'active' | 'archived';
}

export interface ProfileRepositoriesParams {
    page?: number;
    pageSize?: number;
    q?: string;
    sort?: 'updated' | 'name' | 'stars';
}

export interface ContributionQueryOptions {
    range?: 'last_12_months' | 'year';
    year?: number | null;
    timezone?: string | null;
}

export interface TimelineQueryOptions extends ContributionQueryOptions {
    date?: string | null;
    category?: 'all' | 'git' | 'godforge';
    cursor?: string | null;
    pageSize?: number;
}

export function resolveAvatarSrc(avatarUrl?: string | null): string | null {
    if (!avatarUrl) return null;
    if (avatarUrl.startsWith('/api/')) {
        const apiBase = (import.meta.env.VITE_API_BASE_URL || '/api/v1').replace(/\/api\/v1\/?$/, '');
        return `${apiBase}${avatarUrl}`;
    }
    return avatarUrl;
}

export const profileApi = {
    getMyProfile(): Promise<ApiResponse<UserProfile>> {
        return axiosClient.get('/profiles/me').then(r => r.data);
    },
    getProfileByUsername(username: string): Promise<ApiResponse<UserProfile>> {
        return axiosClient.get(`/profiles/${encodeURIComponent(username)}`).then(r => r.data);
    },
    checkUsername(username: string): Promise<ApiResponse<UsernameAvailability>> {
        return axiosClient.get('/profiles/usernames/check', { params: { username } }).then(r => r.data);
    },
    updateUsername(username: string): Promise<ApiResponse<{ username: string }>> {
        return axiosClient.put('/profiles/me/username', { username }).then(r => r.data);
    },
    claimUsername(username: string): Promise<ApiResponse<{ username: string }>> {
        return axiosClient.post('/profiles/me/username', { username }).then(r => r.data);
    },
    updateProfile(payload: UpdateProfilePayload): Promise<ApiResponse<UserProfile>> {
        return axiosClient.put('/profiles/me', payload).then(r => r.data);
    },
    uploadAvatar(file: File): Promise<ApiResponse<UserProfile>> {
        const form = new FormData();
        form.append('file', file);
        return axiosClient.post('/profiles/me/avatar', form, {
            headers: { 'Content-Type': 'multipart/form-data' },
        }).then(r => r.data);
    },
    removeAvatar(): Promise<ApiResponse<UserProfile>> {
        return axiosClient.delete('/profiles/me/avatar').then(r => r.data);
    },
    updateReadme(markdownContent: string | null, expectedVersion?: number): Promise<ApiResponse<UserProfile>> {
        return axiosClient.put('/profiles/me/readme', { markdownContent, expectedVersion }).then(r => r.data);
    },
    deleteReadme(expectedVersion?: number): Promise<ApiResponse<UserProfile>> {
        return axiosClient.delete('/profiles/me/readme', {
            params: expectedVersion !== undefined ? { expectedVersion } : undefined,
        }).then(r => r.data);
    },
    getPinsByUsername(username: string): Promise<ApiResponse<ProfilePinItem[]>> {
        return axiosClient.get(`/profiles/${encodeURIComponent(username)}/pins`).then(r => r.data);
    },
    updatePins(items: ProfilePinInput[]): Promise<ApiResponse<UserProfile>> {
        return axiosClient.put('/profiles/me/pins', { items }).then(r => r.data);
    },
    getMyContributions(options?: ContributionQueryOptions): Promise<ApiResponse<ContributionCalendar>> {
        return axiosClient.get('/profiles/me/contributions', { params: options }).then(r => r.data);
    },
    getContributionsByUsername(username: string, options?: ContributionQueryOptions): Promise<ApiResponse<ContributionCalendar>> {
        return axiosClient.get(`/profiles/${encodeURIComponent(username)}/contributions`, { params: options }).then(r => r.data);
    },
    getMyTimeline(options?: TimelineQueryOptions): Promise<ApiResponse<ContributionTimelinePage>> {
        return axiosClient.get('/profiles/me/timeline', { params: options }).then(r => r.data);
    },
    getTimelineByUsername(username: string, options?: TimelineQueryOptions): Promise<ApiResponse<ContributionTimelinePage>> {
        return axiosClient.get(`/profiles/${encodeURIComponent(username)}/timeline`, { params: options }).then(r => r.data);
    },
    getMyProjects(params?: ProfileProjectsParams): Promise<ApiResponse<ProfilePagedResult<ProfileProjectCard>>> {
        return axiosClient.get('/profiles/me/projects', { params }).then(r => r.data);
    },
    getProjectsByUsername(username: string, params?: ProfileProjectsParams): Promise<ApiResponse<ProfilePagedResult<ProfileProjectCard>>> {
        return axiosClient.get(`/profiles/${encodeURIComponent(username)}/projects`, { params }).then(r => r.data);
    },
    getMyRepositories(params?: ProfileRepositoriesParams): Promise<ApiResponse<ProfilePagedResult<ProfileRepositoryCard>>> {
        return axiosClient.get('/profiles/me/repositories', { params }).then(r => r.data);
    },
    getRepositoriesByUsername(username: string, params?: ProfileRepositoriesParams): Promise<ApiResponse<ProfilePagedResult<ProfileRepositoryCard>>> {
        return axiosClient.get(`/profiles/${encodeURIComponent(username)}/repositories`, { params }).then(r => r.data);
    },
    getMyFollowers(params?: { page?: number; pageSize?: number; q?: string }): Promise<ApiResponse<ProfilePagedResult<ProfileUserSummary>>> {
        return axiosClient.get('/profiles/me/followers', { params }).then(r => r.data);
    },
    getFollowersByUsername(username: string, params?: { page?: number; pageSize?: number; q?: string }): Promise<ApiResponse<ProfilePagedResult<ProfileUserSummary>>> {
        return axiosClient.get(`/profiles/${encodeURIComponent(username)}/followers`, { params }).then(r => r.data);
    },
    getMyFollowing(params?: { page?: number; pageSize?: number; q?: string }): Promise<ApiResponse<ProfilePagedResult<ProfileUserSummary>>> {
        return axiosClient.get('/profiles/me/following', { params }).then(r => r.data);
    },
    getFollowingByUsername(username: string, params?: { page?: number; pageSize?: number; q?: string }): Promise<ApiResponse<ProfilePagedResult<ProfileUserSummary>>> {
        return axiosClient.get(`/profiles/${encodeURIComponent(username)}/following`, { params }).then(r => r.data);
    },
    getMyStars(params?: { page?: number; pageSize?: number; q?: string }): Promise<ApiResponse<ProfilePagedResult<ProfileStarItem>>> {
        return axiosClient.get('/profiles/me/stars', { params }).then(r => r.data);
    },
    getStarsByUsername(username: string, params?: { page?: number; pageSize?: number; q?: string }): Promise<ApiResponse<ProfilePagedResult<ProfileStarItem>>> {
        return axiosClient.get(`/profiles/${encodeURIComponent(username)}/stars`, { params }).then(r => r.data);
    },
    followUser(username: string): Promise<ApiResponse<{ following: boolean; followersCount: number }>> {
        return axiosClient.put(`/profiles/${encodeURIComponent(username)}/follow`).then(r => r.data);
    },
    unfollowUser(username: string): Promise<ApiResponse<{ following: boolean; followersCount: number }>> {
        return axiosClient.delete(`/profiles/${encodeURIComponent(username)}/follow`).then(r => r.data);
    },
    starProject(projectId: string): Promise<ApiResponse<{ starred: boolean; starsCount: number }>> {
        return axiosClient.put(`/projects/${projectId}/star`).then(r => r.data);
    },
    unstarProject(projectId: string): Promise<ApiResponse<{ starred: boolean; starsCount: number }>> {
        return axiosClient.delete(`/projects/${projectId}/star`).then(r => r.data);
    },
    starRepository(repositoryId: string): Promise<ApiResponse<{ starred: boolean; starsCount: number }>> {
        return axiosClient.put(`/repositories/${repositoryId}/star`).then(r => r.data);
    },
    unstarRepository(repositoryId: string): Promise<ApiResponse<{ starred: boolean; starsCount: number }>> {
        return axiosClient.delete(`/repositories/${repositoryId}/star`).then(r => r.data);
    },
};
