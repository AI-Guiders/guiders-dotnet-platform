# GUIDERS-ADR-0071: Dark Cockpit, `IdeSession`-якоря и линейная агрегация в `ArchitectureOracle`

| | |
|---|---|
| **Status** | Proposed · Design baseline (`feat/archanalyze`) |
| **Date** | 2026-12-10 |
| **Tags** | #guiders #architecture #dark-cockpit #ide-session #anchors #graph #oracle |
| **Related** | [GUIDERS-ADR-0070](./GUIDERS-ADR-0070-declarative-architecture-spec-and-pluggable-engines.md) · [GUIDERS-ADR-0060](./GUIDERS-ADR-0060-platform-execution-phase-d-cockpit.md) · [GUIDERS-ADR-0062](./GUIDERS-ADR-0062-ide-solution-session-orchestrator.md) · [GUIDERS-ADR-0063](./GUIDERS-ADR-0063-anchors-federation-reincarnation.md) |

---

## Context

После первого запуска `tools/ArchitectureOracle` ([GUIDERS-ADR-0070](./GUIDERS-ADR-0070-declarative-architecture-spec-and-pluggable-engines.md)) на живой кодовой базе `guiders-platform` (158 сборок, 121 C#-проект) проявились три практические проблемы:

1. **Потеря внимания (нарушение Dark Cockpit):**
   - Полная зелёная схема архитектуры мало полезна в ежедневной работе («на стеночку повесить»), а в системе с десятками проектов и перекрёстных зависимостей смешанный зелёно-красный граф быстро забивает бюджет внимания как человека (NI), так и агента (AI).
   - Вывод списком в стиле «25 обращений к одному и тому же интерфейсу в одном файле» прячет реальную картину: архитектору важно видеть **какие слои и какие проекты** держат нелегальное ребро, а не шум из повторяющихся строк.
2. **Самодельный загрузчик и координаты `file(line,col)`:**
   - В платформе уже существуют `DotNetSlnxGraphSources` / `SolutionSessionHost` (`Execution.Ide.Session`), `DotNetWorkspace.ProjectContext` (`DotNetWorkspace.Core`) и семантические якоря `[Kind:CodeEdit; ...]` (`CSharpBracketAnchorResolve`).
   - Откат в `RoslynEngine` к ручному поиску `.csproj` и формату `file(line,col)` дублирует инфраструктуру и разрывает связку с буферными/IDE-инструментами правки.
3. **Алгоритмика $O(N \cdot D \cdot L^2)$:**
   - Проверка пар слоёв вложенными циклами по всем типам, зависимостям, исходным и целевым слоям квадратично масштабируется с ростом числа слоёв и зашумляет профиль.

---

## Decision

### 1. Принцип Dark Cockpit для архитектурного оракула («норма — не беспокоим»)

По умолчанию `ArchitectureOracle` работает в режиме **Dark Cockpit**:

| Режим / уровень | Что показываем | Что скрыто |
|---|---|---|
| **Default (`graph --actual` / `verify`)** | Только **отклонения**: красные `forbid`-нарушения и оранжевые `undeclared`-связи (не описанные ни в `allow`, ни в `forbid`), плюс только узлы, участвующие в этих отклонениях | Чистые слои, зелёные `allow`-стрелки и `Skipped`-шум. При 0 отклонений — одна строка `Dark Cockpit: all clear` |
| **Полная карта (`--all`)** | Вся топология, включая разрешённые `allow`-связи и все объявленные слои | Ничего — явный режим для документации и обзора «на стенку» |
| **Разбор ребра (`--focus <from->to>`)** | Детализация одного выбранного ребра: все проекты-носители и якоря `[Kind:CodeEdit; ...]` | Остальные рёбра и слои |

Единицей веса на ребре диаграммы и в сводке является **число уникальных проектов-носителей** (`N projects`), а не сырое количество синтаксических обращений. В `verify` по умолчанию выводится **квота якорей на проект** (1–2 репрезентативных якоря на проект), чтобы один «болтливый» файл не вытеснял остальные проекты из лимита.

### 2. Интеграция с `IdeSession` и семантические якоря вместо `file(line,col)`

`RoslynEngine` строится поверх существующих контрактов платформы без собственного парсера решений/MSBuild:

- **Граф решения и исходники:** `DotNetSlnxGraphSources.LoadRuntime` (`IdeSession`), откуда приходят `ProjectNode` (C# / F#), `RelationType.ProjectRef` и тексты файлов из `SessionRuntime.Contents`.
- **Ссылки сборок и пакетов:** `DotNetWorkspace.ProjectContext.Load` (`project.assets.json` + реф-пак) с дополнением из собранных `bin/` (включая sibling-сборки `guiders-fsharp`).
- **Формат нарушений:** вместо `path(line,col)` оракул формирует штатные якоря `[Kind:CodeEdit; File:<relPath>; Member:<MemberName>; Text:<snippet>]` (или `Element:ProjectReference` для `.csproj`), совместимые с `RelationSpecWireBoundary` и `CSharpBracketAnchorResolve` и пригодные для немедленного перехода/правки в буфере.
- **Отрисовка:** при наличии `Graphviz` (`dot`) в окружении CLI умеет отдавать не только исходники `mermaid`/`dot`/`plantuml`, но и готовый `svg`/`png` для прямого визуального просмотра.

### 3. Линейная агрегация через битовые маски слоёв ($O(\text{Units} + \text{Deps})$)

Вместо вложенных переборов `unit -> dep -> fromLayer -> toLayer`:

1. Каждому слою спеки назначается индекс $i \in [0, L)$ и бит `1UL << i` (при $L > 64$ — запасной битовый вектор).
2. Для каждого исходного слоя предвычисляется битовая маска запрещённых/разрешённых целевых слоёв (`forbiddenMask[i]`, `allowedMask[i]`).
3. Цель зависимости сопоставляется со слоями **один раз** через кэш `targetKey -> ulong layerMask` (включая точный учёт `candidates`/`isUsing`, чтобы кэш не смешивал проектные ссылки и вызовы API).
4. Внутри цикла по зависимостям единицы (типа или проекта) делается только `unitTargetMask |= toMask` и квотированная запись сэмпла, если `(toMask & needSampleMask) != 0`. Разложение битов `unitTargetsMask` в матрицу `Layer × Layer` происходит **один раз после** завершения цикла по зависимостям единицы.
5. При `verify` (без `--actual`) `RoslynEngine` запускает `CSharpSyntaxWalker` + `SemanticModel` **только** для проектов, попадающих в активные `fromLayers` или `no_cycles`.

### 4. Пайплайн `CompilerPipeline → Kernel → RenderPipeline` (по образцу `dash-spec`)

Чтобы генератор, проверка и визуализация не смешивались в CLI-оболочке:

- **`CompilerPipeline`** (`ArchitectureSpecLoader`): `.lang` + `.arch` → типизированная `ArchitectureSpec`.
- **`Kernel`** (`ArchitectureKernel` + сменные `IArchitectureEngine`: `archunitnet` / `roslyn`): исполняет проверки (`Verify`) и строит формат-независимую сцену (`ArchitectureScene` — `SceneNode`, `SceneEdge`, Dark Cockpit фильтрация).
- **`RenderPipeline`** (`ArchitectureRenderPipeline` + `IArchitectureSceneRenderer`): проецирует `ArchitectureScene` в **`ELK`** (`flowchart` с `layout: elk` — основной автогенератор по итогам живого сравнения на `Cockpit.*`) или **`A-beta`** (`architecture-beta` с автоматическими `junction`-шинами для хабов), оставляя `dot`/`plantuml` только как fallback.

---

## Consequences

- **Оператор и агент смотрят на одну тёмную панель:** при чистой архитектуре оракул молчит одной строкой; при деградации горят только конкретные проблемные рёбра между слоями с весом в проектах и живыми якорями для правки.
- **Нет «ритуального долга»:** сначала рендерим честную тёмную карту по всей кодовой базе (`modeling`, `notations`, `ir`, `conformance`, `combinations`, `navigation`, `authoring`, `execution`), обсуждаем фактические связи и принимаем решение по каждой — после этого закрепляем строгие правила в `platform.arch`, которые валят сборку на нарушениях.
- **Производительность и предсказуемость:** исключается $O(N \cdot D \cdot L^2)$ в горячих путях обоих движков, а также устраняется дублирование загрузчика проектов.
