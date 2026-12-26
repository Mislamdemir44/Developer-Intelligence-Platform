// Thin API client + shared types for the DIP backend.

export type Role = 'Admin' | 'Manager' | 'Employee'

export interface User {
  id: number
  email: string
  role: Role
  employeeId: number | null
  mustChangePassword?: boolean
}

export const SKILLS = ['Language', 'Framework', 'Architecture', 'DataAccess', 'Testing', 'Security', 'Performance', 'CodeQuality'] as const
export type SkillName = (typeof SKILLS)[number]

export const SKILL_LABELS: Record<string, string> = {
  Language: 'Dil Hakimiyeti',
  Framework: 'Framework / Platform',
  Architecture: 'Mimari',
  DataAccess: 'Veri Erişimi / SQL',
  Testing: 'Test',
  Security: 'Güvenlik',
  Performance: 'Performans',
  CodeQuality: 'Kod Kalitesi',
}

export const LEVELS = ['Junior', 'Mid', 'Senior', 'Expert'] as const

/** Benchmark specialties; "auto" = derived from the languages the person actually writes. */
export const SPECIALTIES: Record<string, string> = {
  auto: 'Otomatik (koddan)',
  dotnet: '.NET (C#)',
  java: 'Java / Kotlin backend',
  android: 'Android (Kotlin / Java)',
  ios: 'iOS (Swift)',
  mobile: 'Mobil (Flutter / React Native)',
  python: 'Python',
  frontend: 'Frontend (JS / TS)',
  fullstack: 'Full-stack',
  go: 'Go',
  general: 'Genel yazılım',
}

export const SUPPORTED_LANGUAGES = ['C#', 'Java', 'Kotlin', 'Python', 'JavaScript', 'TypeScript', 'Go', 'Swift', 'Dart', 'PHP']

export interface DeveloperAccounts {
  gitHubUsername: string | null
  gitHubUserId?: number | null
  gitHubVerifiedAt?: string | null
  aiTool: string | null
  aiAccount: string | null
  editor: string | null
  editorAccount: string | null
  hasWakaTimeKey: boolean
  aiReviewConsent: boolean
  aiReviewConsentAt?: string | null
  weeklyDigest?: boolean
  discoveredEmails?: string[]
}

export interface AccountOptions {
  aiTools: Record<string, string>
  editors: Record<string, string>
}

export interface EmployeeRow {
  id: number
  fullName: string
  email: string
  gitEmails: string
  position: string
  level: string
  specialty: string
  teamId: number | null
  team: string | null
  department: string | null
  gitHubUsername?: string | null
  aiTool?: string | null
  aiAccount?: string | null
  editor?: string | null
  editorAccount?: string | null
  aiReviewConsent?: boolean
  weeklyDigest?: boolean
  hasWakaTimeKey?: boolean
  latest: {
    id: number
    createdAt: string
    codeQualityScore: number | null
    benchmarkFit: number | null
    benchmarkWeightedScore: number | null
    aiUsageRatio: number | null
    aiReviewRatio: number | null
    aiDependency: string
    confidence: number
    suggestedLevel: string | null
    aiCodeScore: number | null
    humanCodeScore: number | null
    weakest: { skill: string; score: number; findingCount: number }[]
  } | null
}

export interface SkillResult {
  skill: string
  score: number | null
  confidence: number
  status: string
  explanation: string
  findingCount: number
  positiveCount: number
  weight: number
  breakdown: { ruleId: string; title: string; severity: string; count: number; penalty: number }[]
  opportunityLines: number
  density: number | null
  bonus: number
  halfScoreDensity: number | null
}

export interface EvidenceItem {
  id: number
  ruleId: string
  rule: string
  skill: string
  severity: 'Info' | 'Minor' | 'Major' | 'Critical'
  isPositive: boolean
  isAiLine: boolean
  filePath: string
  line: number
  message: string
  snippet: string
}

export interface RecommendationItem {
  id: number
  skill: string
  priority: 'High' | 'Medium' | 'Low'
  title: string
  detail: string
  completed: boolean
  /** 'rule' = rule-based analysis, 'rater' = Rater (EvalOps) review */
  source: 'rule' | 'rater'
  filePath: string | null
  line: number | null
}

export interface AssessmentReport {
  id: number
  createdAt: string
  employeeId: number
  employee: { fullName: string; position: string; level: string; specialty: string }
  repository: string | null
  commitSha: string | null
  productionLines: number
  testLines: number
  methods: number
  files: number
  languages?: Record<string, number>
  frameworks?: Record<string, number>
  codeQualityScore: number | null
  confidence: number
  summary: string
  benchmark: {
    name: string | null
    level: string | null
    target: number | null
    weights: Record<string, number> | null
    fit: number | null
    weightedScore: number | null
    coverage: number
    status: string
    explanation: string
    suggestedLevel: string | null
  }
  ai: {
    usageRatio: number | null
    reviewRatio: number | null
    retentionRatio: number | null
    churnRate?: number | null
    aiChurnRate?: number | null
    humanChurnRate?: number | null
    dependency: string
    explanation: string
    ownedLines: number
    aiOwnedLines: number
    comparison: {
      status: string
      aiScore: number | null
      humanScore: number | null
      aiDensity: number | null
      humanDensity: number | null
      explanation: string
    }
  }
  skills: SkillResult[]
  ruleAdvice: Record<string, string>
  evidence: EvidenceItem[]
  recommendations: RecommendationItem[]
}

export interface HistoryItem {
  id: number
  createdAt: string
  repository: string | null
  commitSha?: string | null
  codeQualityScore: number | null
  benchmarkFit: number | null
  aiUsageRatio: number | null
  aiReviewRatio: number | null
  confidence: number
  skills: Record<string, number | null>
}

export class ApiError extends Error {
  status: number
  constructor(status: number, message: string) {
    super(message)
    this.status = status
  }
}

const TOKEN_KEY = 'dip.token'

export const tokenStore = {
  get: (): string | null => {
    try {
      return localStorage.getItem(TOKEN_KEY)
    } catch {
      return null
    }
  },
  set: (t: string | null) => {
    try {
      if (t) localStorage.setItem(TOKEN_KEY, t)
      else localStorage.removeItem(TOKEN_KEY)
    } catch {
      /* storage unavailable */
    }
  },
}

let onUnauthorized: (() => void) | null = null
export function setUnauthorizedHandler(fn: () => void) {
  onUnauthorized = fn
}

export async function api<T = unknown>(path: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers)
  const token = tokenStore.get()
  if (token) headers.set('Authorization', `Bearer ${token}`)
  if (init.body && !(init.body instanceof FormData) && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json')
  }
  const controller = new AbortController()
  const timer = setTimeout(() => controller.abort(), 30000)
  let res: Response
  try {
    res = await fetch(`/api${path}`, { ...init, headers, signal: controller.signal })
  } catch {
    throw new ApiError(0, 'Sunucuya ulaşılamadı (API çalışıyor mu? START.cmd pencerelerini kontrol edin).')
  } finally {
    clearTimeout(timer)
  }
  if (res.status >= 500 && res.status <= 504 && !res.headers.get('content-type')?.includes('json')) {
    throw new ApiError(res.status, `API yanıt vermiyor (${res.status}). API penceresindeki hatayı kontrol edin.`)
  }
  if (res.status === 401 && onUnauthorized && !path.startsWith('/auth/login')) onUnauthorized()
  if (!res.ok) {
    let message = res.status === 429 ? 'Çok fazla deneme yapıldı, lütfen bir dakika sonra tekrar deneyin.' : `${res.status} ${res.statusText}`
    try {
      const body = await res.json()
      message = body.message ?? body.title ?? message
      if (body.errors) message += ': ' + Object.values(body.errors).flat().join(' ')
    } catch {
      /* not json */
    }
    throw new ApiError(res.status, message)
  }
  if (res.status === 204) return undefined as T
  const text = await res.text()
  return (text ? JSON.parse(text) : undefined) as T
}

/** Downloads an authenticated API response as a file (e.g. SARIF export). */
export async function downloadFile(path: string, fallbackName: string) {
  const token = tokenStore.get()
  const res = await fetch(`/api${path}`, { headers: token ? { Authorization: `Bearer ${token}` } : {} })
  if (!res.ok) throw new ApiError(res.status, `${res.status} ${res.statusText}`)
  const blob = await res.blob()
  const match = /filename="?([^";]+)"?/.exec(res.headers.get('content-disposition') ?? '')
  const url = URL.createObjectURL(blob)
  const a = document.createElement('a')
  a.href = url
  a.download = match?.[1] ?? fallbackName
  document.body.appendChild(a)
  a.click()
  a.remove()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}

export const post = <T = unknown>(path: string, body?: unknown) =>
  api<T>(path, { method: 'POST', body: body === undefined ? undefined : JSON.stringify(body) })
export const put = <T = unknown>(path: string, body?: unknown) =>
  api<T>(path, { method: 'PUT', body: JSON.stringify(body) })
export const del = (path: string) => api(path, { method: 'DELETE' })

export const pct = (v: number | null | undefined, digits = 0) =>
  v === null || v === undefined ? '—' : `%${(v * 100).toLocaleString('tr-TR', { minimumFractionDigits: digits, maximumFractionDigits: digits })}`
export const num = (v: number | null | undefined) => (v === null || v === undefined ? '—' : String(Math.round(v)))
export const fmtDate = (s: string | null | undefined) =>
  s ? new Date(s).toLocaleString('tr-TR', { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' }) : '—'
