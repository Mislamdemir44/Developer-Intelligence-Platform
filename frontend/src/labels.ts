// Turkish display labels for values that the API returns as stable English keys.

export const SEVERITY_LABELS: Record<string, string> = { Critical: 'Kritik', Major: 'Önemli', Minor: 'Düşük', Info: 'Bilgi' }
export const SEVERITY_TONES: Record<string, string> = { Critical: 'bad', Major: 'warn', Minor: '', Info: 'muted' }

export const RUN_STATUS_LABELS: Record<string, string> = { Completed: 'Tamamlandı', Failed: 'Başarısız', Running: 'Çalışıyor', Queued: 'Sırada' }
export const RUN_STATUS_TONES: Record<string, string> = { Completed: 'good', Failed: 'bad', Running: 'warn', Queued: 'muted' }

export const DEPENDENCY_LABELS: Record<string, string> = { High: 'Yüksek', Medium: 'Orta', Low: 'Düşük', Unknown: 'Bilinmiyor' }
export const DEPENDENCY_TONES: Record<string, string> = { High: 'bad', Medium: 'warn', Low: 'good', Unknown: 'muted' }

export const PRIORITY_LABELS: Record<string, string> = { High: 'Yüksek', Medium: 'Orta', Low: 'Düşük' }
export const PRIORITY_TONES: Record<string, string> = { High: 'bad', Medium: 'warn', Low: '' }

export const ROLE_LABELS: Record<string, string> = { Admin: 'Sistem yöneticisi', Manager: 'Yönetici', Employee: 'Çalışan' }

export const INSUFFICIENT = 'INSUFFICIENT_EVIDENCE'
export const INSUFFICIENT_LABEL = 'Yetersiz kanıt'

export const label = (map: Record<string, string>, key: string | null | undefined) => (key ? map[key] ?? key : '—')

export const AUDIT_ACTION_LABELS: Record<string, string> = {
  ChangePassword: 'Parola değiştirdi', CreateEmployee: 'Çalışan ekledi', CreateRepository: 'Repo ekledi', CreateUser: 'Kullanıcı ekledi',
  DeleteEmployee: 'Çalışan sildi', DeleteUser: 'Kullanıcı sildi', ExportSarif: 'SARIF indirdi', ImportClaudeLogs: 'Claude kayıtlarını yükledi',
  ImportGitAuthors: 'Yazarları içe aktardı', ListEmployees: 'Çalışan listesini görüntüledi', LoginFailed: 'Başarısız giriş', LoginLockedOut: 'Hesap kilitlendi',
  QueueAnalysis: 'Analiz başlattı', AnonymizeAuthors: 'Repo katkıcılarını anonimleştirdi', DisableAuthorAnonymization: 'Repo anonimleştirmesini kapattı', ScheduleRepository: 'Analiz planını değiştirdi', UpdateBenchmark: 'Seviye kriterini güncelledi',
  UpdateEmployee: 'Çalışanı güncelledi', UpdateRule: 'Kuralı güncelledi', ViewAssessment: 'Raporu görüntüledi', ViewAssessmentHistory: 'Rapor geçmişini görüntüledi',
  ViewClaudeSessions: 'Claude oturumlarını görüntüledi', ViewCommits: 'Commit geçmişini görüntüledi', ViewDashboard: 'Genel bakışı görüntüledi',
  ViewEmployee: 'Çalışanı görüntüledi', ViewRepositoryInsights: 'Repo içgörülerini görüntüledi', ViewSource: 'Kaynak kodu görüntüledi',
  Coach: 'AI Koç yorumunu görüntüledi', CoachLlm: 'AI Koç yorumunu Rater (EvalOps) ile yazdırdı', SetRepositoryToken: 'Repo erişim anahtarı kaydetti',
  ClearRepositoryToken: 'Repo erişim anahtarını sildi',
  UpdateAccounts: 'Geliştirici hesaplarını güncelledi', LinkEmployee: 'Giriş hesabı çalışan kaydına bağlandı', GiveReviewConsent: 'Rater (EvalOps) onayı verdi', WithdrawReviewConsent: 'Rater (EvalOps) onayını geri aldı', ViewCodeReview: 'Rater (EvalOps) değerlendirmesini görüntüledi',
  RequestCodeReview: 'Rater (EvalOps) değerlendirmesi istedi', UpdateSetting: 'Entegrasyon ayarını değiştirdi', RequestSync: 'Senkronizasyon başlattı',
}
export const AUDIT_RESOURCE_LABELS: Record<string, string> = {
  User: 'Kullanıcı', Employee: 'Çalışan', Repository: 'Repo', Assessment: 'Değerlendirme', AnalysisRun: 'Analiz', Benchmark: 'Seviye kriteri',
  Rule: 'Kural', Dashboard: 'Genel bakış', Setting: 'Ayar',
}
