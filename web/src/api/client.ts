import type {
  Account, AndroidApp, Apk, AppPatch, Billing, ChatMessage, ChatThread, Chore, ChoreApproval, ChoreInput, ContactInput, Dashboard, Device, Kid, KidDetail,
  KidMedia, KidPatch, KidPhone, KidRequest, KidTexts, LauncherLook, NewApp, PairingCode, PhoneRules, PhoneText, Platform, Report, SetupQr,
  TimeCode, UnlockCode, WifiInput, RemoteStart, RemoteStatus,
  FamilyMap, KidSafety, KidTrail, LevelId, LocationSettings, MapPlace, TextingWho, WebPatch,
  BrowseAnswer, KidPc, PcCategory, PcFolder, PcRules, PcSetupCode, WindowsApp,
} from './types';

export class ApiError extends Error {
  readonly status: number;
  readonly locked: boolean;
  constructor(message: string, status: number, locked = false) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.locked = locked;
  }
}

export type FetchLike = (input: string, init?: RequestInit) => Promise<Response>;

export interface ApiHooks {
  /** Called on any 401 (the session is missing or has ended). */
  onUnauthorized?: () => void;
  /** Called on a 402 whose body carries locked:true (trial over, no plan). */
  onLocked?: () => void;
}

const FALLBACK: Record<number, string> = {
  401: 'Please sign in again.',
  402: 'Your free trial has ended. Choose a plan to keep using the console.',
  404: 'That could not be found. It may have been removed.',
  429: 'Too many tries. Please wait a little and try again.',
  503: 'This is not available right now. Please try again later.',
};

function isRecord(v: unknown): v is Record<string, unknown> {
  return typeof v === 'object' && v !== null;
}

/** A sentence a parent can read, for any thrown value. */
export function errorMessage(e: unknown): string {
  if (e instanceof ApiError) return e.message;
  return 'Something went wrong. Please try again.';
}

export function createApi(fetchFn: FetchLike, hooks: ApiHooks = {}) {
  /** `file`: the body is a file (an APK upload), sent as it is with the headers the server asks for. */
  async function request<T>(method: string, path: string, body?: unknown, file?: { data: Blob; name: string }): Promise<T> {
    let res: Response;
    try {
      res = await fetchFn(path, file ? {
        method,
        credentials: 'include',
        headers: { Accept: 'application/json', 'Content-Type': 'application/vnd.android.package-archive', 'X-FSW-Upload': '1', 'X-Filename': encodeURIComponent(file.name) },
        body: file.data,
      } : {
        method,
        credentials: 'include',
        headers: body === undefined
          ? { Accept: 'application/json' }
          : { Accept: 'application/json', 'Content-Type': 'application/json' },
        body: body === undefined ? undefined : JSON.stringify(body),
      });
    } catch {
      throw new ApiError('Cannot reach Family Screen Warden. Check your connection and try again.', 0);
    }

    let data: unknown = null;
    const text = await res.text();
    if (text) {
      try { data = JSON.parse(text); } catch { data = null; }
    }

    if (res.ok) return data as T;

    const serverMsg = isRecord(data) && typeof data.error === 'string' && data.error ? data.error : null;
    const locked = res.status === 402 && isRecord(data) && data.locked === true;
    const err = new ApiError(
      serverMsg ?? FALLBACK[res.status] ?? 'Something went wrong. Please try again.',
      res.status,
      locked,
    );
    if (res.status === 401) hooks.onUnauthorized?.();
    else if (locked) hooks.onLocked?.();
    throw err;
  }

  const get = <T>(p: string) => request<T>('GET', p);
  const post = <T>(p: string, b: unknown = {}) => request<T>('POST', p, b);
  const patch = <T>(p: string, b: unknown) => request<T>('PATCH', p, b);
  const put = <T>(p: string, b: unknown) => request<T>('PUT', p, b);
  const del = <T>(p: string) => request<T>('DELETE', p);
  const id = encodeURIComponent;

  return {
    request,
    requestLink: (email: string) => post<{ ok: true; devLink?: string }>('/api/auth/request-link', { email }),
    logout: () => post<{ ok: true }>('/api/auth/logout'),
    config: () => get<{ billingEnabled: boolean }>('/api/config'),
    me: () => get<{ account: Account; billingEnabled?: boolean }>('/api/me'),
    updateAccount: (b: { timezone?: string; pin?: string; parentName?: string | null }) => patch<unknown>('/api/account', b),

    dashboard: () => get<Dashboard>('/api/dashboard'),
    pauseAll: (paused: boolean) => post<unknown>('/api/pause-all', { paused }),

    kids: () => get<{ kids: Kid[] }>('/api/kids'),
    createKid: (b: { name: string; color?: string }) => post<unknown>('/api/kids', b),
    kid: (kidId: string) => get<KidDetail>(`/api/kids/${id(kidId)}`),
    updateKid: (kidId: string, b: KidPatch) => patch<unknown>(`/api/kids/${id(kidId)}`, b),
    deleteKid: (kidId: string) => del<unknown>(`/api/kids/${id(kidId)}`),
    grant: (kidId: string, minutes: number) => post<unknown>(`/api/kids/${id(kidId)}/grant`, { minutes }),
    lock: (kidId: string, locked: boolean) => post<unknown>(`/api/kids/${id(kidId)}/lock`, { locked }),

    createApp: (kidId: string, b: NewApp) => post<unknown>(`/api/kids/${id(kidId)}/apps`, b),
    updateApp: (appId: string, b: AppPatch) => patch<unknown>(`/api/apps/${id(appId)}`, b),
    deleteApp: (appId: string) => del<unknown>(`/api/apps/${id(appId)}`),

    createContact: (kidId: string, b: ContactInput) => post<unknown>(`/api/kids/${id(kidId)}/contacts`, b),
    updateContact: (cId: string, b: Partial<ContactInput>) => patch<unknown>(`/api/contacts/${id(cId)}`, b),
    deleteContact: (cId: string) => del<unknown>(`/api/contacts/${id(cId)}`),

    devices: () => get<{ devices: Device[] }>('/api/devices'),
    pairingCode: (kidId: string, platform: Platform) =>
      post<PairingCode>('/api/devices/pairing-code', { kidId, platform }),
    updateDevice: (dId: string, b: { name?: string; kidId?: string }) => patch<unknown>(`/api/devices/${id(dId)}`, b),
    deleteDevice: (dId: string) => del<unknown>(`/api/devices/${id(dId)}`),

    requests: (status: 'pending' | 'all') => get<{ requests: KidRequest[] }>(`/api/requests?status=${status}`),
    decide: (rId: string, approve: boolean) => post<unknown>(`/api/requests/${id(rId)}/decide`, { approve }),

    reports: (kidId: string, days: 7 | 30) => get<Report>(`/api/reports?kidId=${id(kidId)}&days=${days}`),

    // Phones, chores, texts and APKs.
    androidApp: () => get<AndroidApp>('/api/android-app'),
    setupQr: (kidId: string, wifi: WifiInput | null) => post<SetupQr>('/api/devices/android-qr', wifi ? { kidId, wifi } : { kidId }),
    unlockCode: (dId: string) => post<UnlockCode>(`/api/devices/${id(dId)}/unlock-code`),
    kidPhone: (kidId: string) => get<KidPhone>(`/api/kids/${id(kidId)}/phone`),
    savePhoneRules: (kidId: string, b: PhoneRules) => put<unknown>(`/api/kids/${id(kidId)}/phone-rules`, b),
    saveLauncher: (kidId: string, b: LauncherLook) => put<unknown>(`/api/kids/${id(kidId)}/launcher`, b),
    setContactAlways: (cId: string, always: boolean) => patch<unknown>(`/api/contacts/${id(cId)}`, { always }),
    timeCode: (kidId: string, minutes: number) => post<TimeCode>(`/api/kids/${id(kidId)}/time-code`, { minutes }),
    chores: (kidId: string) => get<{ chores: Chore[] }>(`/api/kids/${id(kidId)}/chores`),
    createChore: (kidId: string, b: ChoreInput) => post<unknown>(`/api/kids/${id(kidId)}/chores`, b),
    updateChore: (cId: string, b: Partial<ChoreInput & { active: boolean }>) => patch<unknown>(`/api/chores/${id(cId)}`, b),
    deleteChore: (cId: string) => del<unknown>(`/api/chores/${id(cId)}`),
    choreApprovals: (status: 'pending' | 'all') => get<{ approvals: ChoreApproval[] }>(`/api/chore-approvals?status=${status}`),
    decideChore: (aId: string, approve: boolean) => post<unknown>(`/api/chore-approvals/${id(aId)}/decide`, { approve }),
    chatThreads: () => get<{ threads: ChatThread[] }>('/api/chat/threads'),
    chat: (thread = 'family') => get<{ maxLength: number; messages: ChatMessage[] }>(`/api/chat?thread=${encodeURIComponent(thread)}`),
    sendChat: (text: string, thread = 'family') => post<unknown>('/api/chat', { text, thread }),
    deleteChat: (mId: string) => del<unknown>(`/api/chat/${id(mId)}`),
    kidTexts: (kidId: string) => get<KidTexts>(`/api/kids/${id(kidId)}/texts`),
    textThread: (kidId: string, thread: string) => get<{ thread: string; names: string[]; texts: PhoneText[] }>(`/api/kids/${id(kidId)}/texts/thread?t=${id(thread)}`),
    deleteHeldText: (tId: string) => post<unknown>(`/api/texts/${id(tId)}/delete`),
    blockNumber: (kidId: string, phone: string) => post<unknown>(`/api/kids/${id(kidId)}/blocked-numbers`, { phone }),
    unblockNumber: (kidId: string, num: string) => del<unknown>(`/api/kids/${id(kidId)}/blocked-numbers/${id(num)}`),
    kidMedia: (kidId: string) => get<KidMedia>(`/api/kids/${id(kidId)}/media`),
    deleteMedia: (mId: string) => del<unknown>(`/api/media/${id(mId)}`),
    endMediaLink: (mId: string) => del<unknown>(`/api/media/${id(mId)}/link`),
    apks: () => get<{ maxBytes: number; apks: Apk[] }>('/api/apks'),
    uploadApk: (name: string, file: File) => request<{ apk: Apk }>('POST', `/api/apks/upload?name=${id(name)}`, undefined, { data: file, name: file.name }),
    deleteApk: (aId: string) => del<unknown>(`/api/apks/${id(aId)}`),
    pushApk: (aId: string, kidIds: string[]) => post<{ phones: number; pushed: number }>(`/api/apks/${id(aId)}/push`, { kidIds }),

    // Windows PCs: the installer, a setup code, one kid's PCs and apps, installs and folder listings.
    windowsApp: () => get<WindowsApp>('/api/windows-app'),
    pcSetupCode: (name?: string) => post<PcSetupCode>('/api/devices/pc-setup-code', name ? { name } : {}),
    watchOnly: (dId: string, watchOnly: boolean) => post<unknown>(`/api/devices/${id(dId)}/watch`, { watchOnly }),
    turnOff: (dId: string, cancel = false) => post<{ ok: true; cancelled?: string }>(`/api/devices/${id(dId)}/shutdown`, cancel ? { cancel: true } : {}),
    kidPc: (kidId: string) => get<KidPc>(`/api/kids/${id(kidId)}/pc`),
    savePcRules: (kidId: string, b: PcRules) => put<unknown>(`/api/kids/${id(kidId)}/pc-rules`, b),
    addPcApp: (kidId: string, b: { name: string; exe?: string | null; category?: PcCategory; allowed?: boolean }) => post<unknown>(`/api/kids/${id(kidId)}/pc-apps`, b),
    movePcApps: (kidId: string, appIds: string[], to: string) => post<{ moved: number }>(`/api/kids/${id(kidId)}/pc-apps/move`, { appIds, to }),
    allowFolder: (kidId: string, folder: string, allowed: boolean) => post<{ changed: number }>(`/api/kids/${id(kidId)}/pc-apps/folder-allow`, { folder, allowed }),
    createFolder: (kidId: string, name: string) => post<{ id: string; folders: PcFolder[] }>(`/api/kids/${id(kidId)}/app-folders`, { name }),
    renameFolder: (fId: string, name: string) => patch<unknown>(`/api/app-folders/${id(fId)}`, { name }),
    deleteFolder: (fId: string) => del<unknown>(`/api/app-folders/${id(fId)}`),
    installOnPc: (dId: string, catalogId: string) => post<unknown>(`/api/devices/${id(dId)}/install`, { catalogId }),
    browsePc: (dId: string, path: string) => post<{ id: string }>(`/api/devices/${id(dId)}/browse`, { path }),
    browseAnswer: (dId: string, reqId: string) => get<BrowseAnswer>(`/api/devices/${id(dId)}/browse/${id(reqId)}`),

    // Remote desktop: the guardian attestation, then starting / ending / switching a session (windows/REMOTE.md).
    attestGuardian: () => post<{ account: Account }>('/api/account/attest'),
    startRemote: (dId: string, mode: 'view' | 'control') => post<RemoteStart>(`/api/devices/${id(dId)}/remote`, { mode }),
    remoteStatus: (sid: string) => get<RemoteStatus>(`/api/remote/${id(sid)}`),
    endRemote: (sid: string) => post<{ ok: true }>(`/api/remote/${id(sid)}/end`),
    setRemoteMode: (sid: string, mode: 'view' | 'control') => post<{ ok: true; mode: string }>(`/api/remote/${id(sid)}/mode`, { mode }),

    // Levels and safe browsing.
    kidSafety: (kidId: string) => get<KidSafety>(`/api/kids/${id(kidId)}/safety`),
    useLevel: (kidId: string, level: LevelId, only?: string) => post<unknown>(`/api/kids/${id(kidId)}/safety/level`, only ? { level, only } : { level }),
    saveBirthday: (kidId: string, birthday: string | null) => put<unknown>(`/api/kids/${id(kidId)}/safety/birthday`, { birthday }),
    saveWeb: (kidId: string, b: WebPatch) => put<unknown>(`/api/kids/${id(kidId)}/safety/web`, b),
    siteRule: (kidId: string, host: string, allow: boolean, remove = false) => post<{ host: string }>(`/api/kids/${id(kidId)}/safety/site`, { host, allow, remove }),
    saveTexting: (kidId: string, who: TextingWho) => put<unknown>(`/api/kids/${id(kidId)}/safety/texting`, { who }),

    // The live map of the kids' phones.
    familyMap: (live: boolean) => get<FamilyMap>(`/api/location${live ? '?live=1' : ''}`),
    kidTrail: (kidId: string, day: string) => get<KidTrail>(`/api/kids/${id(kidId)}/location/trail?day=${id(day)}`),
    saveLocationSettings: (kidId: string, b: LocationSettings) => put<unknown>(`/api/kids/${id(kidId)}/location/settings`, b),
    clearLocation: (kidId: string) => del<{ removed: number }>(`/api/kids/${id(kidId)}/location`),
    ringPhone: (kidId: string) => post<{ message: string }>(`/api/kids/${id(kidId)}/ring`),
    createPlace: (b: Omit<MapPlace, 'id'>) => post<{ place: MapPlace }>('/api/places', b),
    deletePlace: (pId: string) => del<unknown>(`/api/places/${id(pId)}`),
    answerCheckIn: (cId: string, text: string) => post<unknown>(`/api/checkins/${id(cId)}/answer`, { text }),

    billing: () => get<Billing>('/api/billing'),
    checkout: (interval: 'month' | 'year') => post<{ url: string }>('/api/billing/checkout', { interval }),
    portal: () => post<{ url: string }>('/api/billing/portal'),
  };
}

export type Api = ReturnType<typeof createApi>;
