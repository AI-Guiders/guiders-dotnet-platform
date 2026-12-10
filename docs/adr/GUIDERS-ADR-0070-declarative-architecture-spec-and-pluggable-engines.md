# GUIDERS-ADR-0070: Декларативная архитектурная спека ($\mathcal{L}(\Sigma_{\text{arch}})$) и сменные движки исполнения (`engine`)

| | |
|---|---|
| **Status** | Accepted · Implemented on `feat/archanalyze` (`tools/ArchitectureOracle`: `archunitnet` + `roslyn` + `dot`/`mermaid`/`plantuml`) |
| **Date** | 2026-12-10 |
| **Tags** | #guiders #architecture #dsl #living-spec #archunitnet #roslyn #sourcegen #oracle |
| **Related** | [GUIDERS-ADR-0001](./GUIDERS-ADR-0001-platform-boundary.md) · [GUIDERS-ADR-0006](./GUIDERS-ADR-0006-confederation-charter.md) · [GUIDERS-ADR-0068](./GUIDERS-ADR-0068-everything-as-code-gdl-rails.md) · [GUIDERS-FSHARP-ADR-0012](https://github.com/AI-Guiders/guiders-fsharp/blob/develop/docs/adr/GUIDERS-FSHARP-ADR-0012-parametric-language-spine-from-dashspec.md) |

---

## Context

Архитектурные границы платформы (`Modeling` vs `Execution`, запрет UI/IO-протечек, изоляция планет) до сих пор проверяются либо вручную, либо разрозненными ad-hoc тестами, а схемы в Markdown и диаграммах живут отдельно от проверок и быстро устаревают.

С выходом параметрического микроядра `AIGuiders.Platform.Modeling.Language.Parse` ($\mathcal{L}(\Sigma)$, `GUIDERS-FSHARP-ADR-0012`) с самоописанием языка (`module language`) и рекурсивным `WiringGraph` появилась возможность описывать архитектурные правила как **декларативную живую спецификацию**, полностью отвязанную от конкретного инструмента анализа или рендера.

---

## Decision

### 1. Разделение: Спека (`Modeling`) vs Движок исполнения (`engine` / `Execution`)

По аналогии с разделением спеки и `runtime`/коннекторов в `DashSpec`:

- **Декларативная спека (`*.arch`):** задаёт только предметную истину архитектуры — участников (`layers` с `with`-дефолтами через `Construct`), допустимую топологию (`allow` стрелками `->`), явные барьеры (`forbid` стрелками `->`) и структурные инварианты (`strict_allow`, `no_cycles`), а также `///` документацию правил. Спека **не знает** о `ArchUnitNET`, `Roslyn`, `Graphviz` или способе запуска.
- **Синтаксис как внешний плагин:** профиль языка описывается декларативно на самом языке в `tools/ArchitectureOracle/specs/architecture.lang` (`module language architecture`) поверх общего микроядра `AIGuiders.Platform.Modeling.Language.Parse` (подключённого в `eng/Guiders.Modeling.props` через `UseGuidersModelingLanguageParse`).
- **Граница доменов:** `module architecture` отвечает исключительно за структуру, слои и зависимости кода. Аудит лицензий и внешних пакетов (`module legal` / `licensing`) выносится в отдельный плагин (`dependency checker`) и не смешивается с архитектурными правилами.

### 2. Сменные движки исполнения (`engine`)

Один и тот же граф правил (`WiringGraph` + `layers`/`invariants` из `UnitEnvelope`) исполняется за единым портом сменными движками (`engine`):

| `engine` | Назначение | Сильная сторона |
|---|---|---|
| `archunitnet` | Проверка скомпилированных сборок (`tools/ArchitectureOracle` CLI + xUnit) | Видит межпроектные зависимости одновременно по C#, F# и `.razor` |
| `roslyn` | Прямой анализ через Roslyn `Compilation` / `SemanticModel` API внутри оракула (без отдельного `Analyzer.dll`) | Точные позиции в `.cs`, минимум обвязки для CLI и CI; IDE-`DiagnosticAnalyzer` / `sourcegen` остаются опциональным слоем доставки |
| `render` (`graphviz` / `mermaid` / `plantuml`) | Сменный проектор `WiringGraph` / `allow`-топологии в DOT, Mermaid, PlantUML или SVG | Живая архитектурная схема из того же SSOT, что и проверки; сразу подсвечивает нарушения изоляции (например, протечки в `Host`) |

Смена движка не требует менять ни синтаксис `.arch`, ни сами файлы спецификаций.

---

## Consequences

- **Единый источник истины:** схема архитектуры, документация (`///`) и исполняемые барьеры в CI/IDE питаются из одного `.arch`-артефакта.
- **Ускорение разработки следующих доменов:** та же схема (`*.lang` + `Language.Parse` → `WiringGraph` / `Construct` → сменный `engine`) переиспользуется для поведенческих сценариев (`behaviour`), протоколов (`interactions`) и проверок зависимостей (`legal`), не плодя новые парсеры.
- **Реализованный срез (`feat/archanalyze`):** `tools/ArchitectureOracle` (`architecture-oracle` CLI + `ArchitectureOracleTests`) поддерживает `check`, `verify --engine archunitnet|roslyn|all` и `graph --fmt dot|mermaid|plantuml` поверх `specs/architecture.lang` и `specs/platform.arch`.
- **Следующий шаг:** при необходимости включить `architecture-oracle verify` в `.github/workflows/ci.yml` и переиспользовать ту же схему для доменов `legal` (`licensing`) / `behaviour`.
