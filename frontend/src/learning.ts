/**
 * Curated, stable learning resources per competence area. Shown next to recommendations so the developer knows where to
 * study a topic. Only long-lived official / well-known references are listed.
 */
export interface LearningLink { title: string; url: string }

export const LEARNING: Record<string, LearningLink[]> = {
  Security: [
    { title: 'OWASP Top 10', url: 'https://owasp.org/www-project-top-ten/' },
    { title: 'OWASP Cheat Sheet Series', url: 'https://cheatsheetseries.owasp.org/' },
    { title: 'SQL Injection Prevention (OWASP)', url: 'https://cheatsheetseries.owasp.org/cheatsheets/SQL_Injection_Prevention_Cheat_Sheet.html' },
  ],
  Testing: [
    { title: 'The Practical Test Pyramid (Martin Fowler)', url: 'https://martinfowler.com/articles/practical-test-pyramid.html' },
    { title: 'Unit testing best practices (Microsoft Learn)', url: 'https://learn.microsoft.com/en-us/dotnet/core/testing/unit-testing-best-practices' },
  ],
  Architecture: [
    { title: '.NET mimari rehberleri (Microsoft Learn)', url: 'https://learn.microsoft.com/en-us/dotnet/architecture/' },
    { title: 'Design Patterns (Refactoring.Guru)', url: 'https://refactoring.guru/design-patterns' },
  ],
  DataAccess: [
    { title: 'EF Core performans (Microsoft Learn)', url: 'https://learn.microsoft.com/en-us/ef/core/performance/' },
    { title: 'Use The Index, Luke — SQL performansı', url: 'https://use-the-index-luke.com/' },
  ],
  Performance: [
    { title: 'Async/await best practices (Microsoft)', url: 'https://learn.microsoft.com/en-us/archive/msdn-magazine/2013/march/async-await-best-practices-in-asynchronous-programming' },
    { title: 'ASP.NET Core best practices', url: 'https://learn.microsoft.com/en-us/aspnet/core/fundamentals/best-practices' },
  ],
  CodeQuality: [
    { title: 'Code smells ve refactoring (Refactoring.Guru)', url: 'https://refactoring.guru/refactoring/smells' },
    { title: 'Google Engineering Practices — code review', url: 'https://google.github.io/eng-practices/' },
  ],
  Language: [
    { title: 'C# kodlama kuralları', url: 'https://learn.microsoft.com/en-us/dotnet/csharp/fundamentals/coding-style/coding-conventions' },
    { title: 'PEP 8 — Python stil rehberi', url: 'https://peps.python.org/pep-0008/' },
    { title: 'Kotlin coding conventions', url: 'https://kotlinlang.org/docs/coding-conventions.html' },
  ],
  Framework: [
    { title: 'ASP.NET Core best practices', url: 'https://learn.microsoft.com/en-us/aspnet/core/fundamentals/best-practices' },
    { title: 'Android uygulama mimarisi rehberi', url: 'https://developer.android.com/topic/architecture' },
    { title: 'Spring Boot dokümantasyonu', url: 'https://docs.spring.io/spring-boot/' },
  ],
}

export const learningFor = (skill: string): LearningLink[] => LEARNING[skill] ?? []
