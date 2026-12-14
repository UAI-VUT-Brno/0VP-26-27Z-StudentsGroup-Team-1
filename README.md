# UAI.ZeroVP – ukázkové API pro výuku Dockeru

Jednoduché REST API pro správu úkolů (ToDo), rozdělené do tří projektů.
Slouží jako výchozí bod pro navazující lekce o kontejnerizaci.

## Struktura repozitáře


```text
UAI.ZeroVP.sln                 solution – zůstává v kořeni
src/                           zdrojový kód aplikace
├─ UAI.ZeroVP.DTO/              kontrakt API
├─ UAI.ZeroVP.Data/             entity a úložiště
└─ UAI.ZeroVP.API/              webové API, kontrolery, mapování, MCP
tests/                         automatizované testy
docs/                          projektová dokumentace
scripts/                       pomocné skripty
.claude/                       konfigurace a definice AI agentů
.github/workflows/             automatizované kontroly v GitHub Actions
SOUL.md                        společná pravidla AI agentů
Dockerfile                     sestavení kontejnerového obrazu
docker-compose.yml             konfigurace více kontejnerů
```


Aplikace se sestavuje vždy **z kořene repozitáře** – jak `dotnet build`,
tak `docker build`. Podrobnosti v [docs/docker.md](docs/docker.md).

| Projekt | Typ | Obsah | Závislosti |
|---|---|---|---|
| `UAI.ZeroVP.DTO` | Class library | Kontrakt API – `TodoItemDto`, `CreateTodoItemRequest`, `CreateRepeatingTodoItemRequest`, `UpdateTodoItemRequest`, `InstanceInfoDto`, výčet `TodoPriority` | žádné |
| `UAI.ZeroVP.Data` | Class library | Entita `TodoItem` a její výčet `TodoItemPriority`, rozhraní `ITodoRepository`, paměťová implementace `InMemoryTodoRepository`, ukládání do souboru JSON, registrace do DI | žádné |
| `UAI.ZeroVP.API` | ASP.NET Core Web API | Kontrolery, mapování entita ↔ DTO (včetně priority), konfigurace pipeline | `DTO`, `Data` |


Závislosti mezi projekty jsou jednosměrné a nevytvářejí cykly:

- `UAI.ZeroVP.API` závisí na `UAI.ZeroVP.Data` a `UAI.ZeroVP.DTO`.
- `UAI.ZeroVP.Data` ani `UAI.ZeroVP.DTO` nezávisí na ostatních projektech aplikace.
  Datová vrstva proto kontrakt API nezná: prioritu má jako vlastní výčet
  `TodoItemPriority` a na `TodoPriority` z kontraktu ji převádí až mapování v API.

Kontrolery a MCP nástroje přistupují k úložišti prostřednictvím rozhraní
`ITodoRepository`, nikoliv přímo prostřednictvím konkrétní implementace.


## Úložiště dat

API ukládá úkoly do souboru JSON. Každá operace si soubor zamkne, přečte, provede změnu
a hned ho uloží, takže úkoly přežijí restart a soubor může sdílet několik běžících instancí.
Every operation reloads the actual file under the lock, including same-length external edits with restored timestamps.
Use cooperating processes on supported local storage; see the [storage guarantees and limits](docs/persistence.md).
Souběžné změny téhož úkolu se nepřepisují: každý úkol má verzi a změna ze staré verze skončí `409 Conflict`.
Výchozí soubor je `data/todos.json` vůči kořeni aplikace;
cestu mění nastavení `Todo:Storage:FilePath` (v kontejneru `Todo__Storage__FilePath`).
Prázdná cesta ukládání vypne a data žijí jen v paměti.
Podrobnosti v [docs/persistence.md](docs/persistence.md).


V kontejneru bez svazku se soubor s odstraněním kontejneru ztratí a každá
replika má vlastní data. Konfigurace Docker Compose používá společný
pojmenovaný svazek pro data všech tří instancí.

Podrobnosti v [docs/docker.md](docs/docker.md).


Když soubor ještě neexistuje (nebo je poškozený), vkládají se při startu čtyři ukázkové úkoly. Vypnout je lze nastavením:

```jsonc
// appsettings.json
"Todo": { "SeedSampleData": false }
```

nebo proměnnou prostředí `Todo__SeedSampleData=false` (dvojité podtržítko = oddělovač sekcí).

## Spuštění

```bash
dotnet run --project src/UAI.ZeroVP.API
```

API naslouchá na `http://localhost:5258`. Kořen `/` přesměruje na Swagger UI
(nebo na seznam úkolů, pokud je Swagger vypnutý).

### Více instancí

```bash
./scripts/run-instances.sh
```

spustí tři instance `api-5001`, `api-5002` a `api-5003` na portech 5001–5003 nad společným
souborem s úkoly. Která instance odpověděla, ukazuje `GET /api/info`, hlavička `X-Instance-Id`
a každý řádek logu. Jméno instance se nastavuje přes `Instance:Name` (`Instance__Name`).
Podrobnosti v [docs/multiple-instances.md](docs/multiple-instances.md).

## Endpointy

| Metoda | Cesta | Popis |
|---|---|---|
| `GET` | `/api/todos` | Seznam úkolů; volitelné filtry `?userId=<id>` a `?isCompleted=true\|false`, které lze kombinovat, a stránkování `?skip=<n>&take=<1–1000>` |
| `GET` | `/api/todos/{id}` | Detail úkolu |
| `POST` | `/api/todos` | Založení úkolu → `201 Created` + hlavička `Location` |
| `POST` | `/api/todos/repeat` | Založení týdně se opakujícího úkolu → `201 Created` se všemi výskyty |
| `PUT` | `/api/todos/{id}` | Úplná aktualizace úkolu včetně termínu; s hlavičkou `If-Match` vrátí při souběžné změně `412 Precondition Failed`, s polem `version` `409 Conflict` |
| `PATCH` | `/api/todos/{id}` | Částečná změna úkolu: `{"isCompleted": true}` ho dokončí, `false` znovu otevře |
| `POST` | `/api/todos/{id}/complete` | Zastaralé – totéž co `PATCH` s `{"isCompleted": true}`; zůstává kvůli stávajícím klientům |
| `DELETE` | `/api/todos/{id}` | Smazání úkolu → `204 No Content`; s hlavičkou `If-Match` jen v načtené verzi |
| `GET` | `/api/info` | Jméno instance, hostname, prostředí, doba běhu, počet úkolů v úložišti |
| `GET` | `/health` | Kontrola zdraví včetně úložiště (`200 Healthy` / `503 Unhealthy`) – použije ji `HEALTHCHECK` v Dockerfile |
| `GET` | `/swagger` | Interaktivní dokumentace Swagger UI |
| `GET` | `/openapi/v1.json` | Popis API ve formátu OpenAPI |
| `GET` | `/openapi/v1.yaml` | Stejný popis API ve formátu YAML |

Chybové odpovědi mají jednotný tvar `ProblemDetails` (RFC 9457).
Každá odpověď nese hlavičku `X-Instance-Id` se jménem instance, která ji obsloužila.

Jedna IP adresa smí poslat nejvýše 300 požadavků za 10 sekund (na každou instanci zvlášť);
další dostane `429 Too Many Requests` s hlavičkou `Retry-After`. `/health` se neomezuje.
Limit se nastavuje v sekci `RateLimiting` (`RateLimiting__Enabled`, `RateLimiting__PermitLimit`,
`RateLimiting__WindowSeconds`). Za reverzní proxy vidí API adresu proxy, takže limit pak sdílejí všichni klienti.
Připravené požadavky k odzkoušení jsou v souboru `src/UAI.ZeroVP.API/UAI.ZeroVP.API.http`.

### Uživatel úkolu

Každý úkol patří uživateli. `POST /api/todos` i `POST /api/todos/repeat` vyžadují pole `userId`
(jméno, ID nebo e-mail, 1–100 znaků, mezery na okrajích se odříznou); chybějící nebo prázdná hodnota
vrátí `400`. Všechny odpovědi s úkolem `userId` obsahují. Uživatel se po založení nemění –
`PUT /api/todos/{id}` pole `userId` ignoruje. Zatím jde jen o řetězec bez ověření (žádné přihlášení).
Ukázkové úkoly patří uživateli `demo`, úkoly ze souboru uloženého před zavedením uživatelů mají `userId: null`.

### Termín a verze úkolu

`POST /api/todos` i `PUT /api/todos/{id}` přijímají volitelné pole `dueAtUtc` (ISO 8601, např.
`2026-10-26T09:00:00Z`; hodnota bez časové zóny se bere jako UTC, jiný posun se převede na UTC).
`PUT` je úplná aktualizace: když `dueAtUtc` v těle chybí nebo je `null`, termín se smaže.

Každý úkol má v odpovědi pole `version`. Nový úkol má 0 a každá změna ji zvýší o jedna.
Když klient pošle v `PUT` načtenou `version` a úkol mezitím změnil někdo jiný, API vrátí
`409 Conflict` a změnu neuloží – klient má úkol načíst znovu. Bez pole `version` se změna
uloží nad aktuální verzí. I tak se dva souběžné zápisy nepřepíšou: úložiště porovná verzi
a zápis atomicky a pozdější z nich dostane `409`.

Standardní cesta HTTP je hlavička `ETag` a `If-Match` (RFC 9110). Každá odpověď s jedním úkolem
(`GET`, `POST`, `PUT`, `PATCH /api/todos/{id}`) nese `ETag` s jeho verzí v uvozovkách, např. `"3"`.
`PUT`, `PATCH` i `DELETE` s hlavičkou `If-Match: "3"` úkol změní nebo smažou, jen pokud má pořád
verzi 3; jinak vrátí `412 Precondition Failed` a nic nezmění. `If-Match: *` připustí jakoukoli verzi,
slabý ETag (`W/"3"`) neodpovídá nikdy. Na neexistující úkol vrátí požadavek s `If-Match` také `412`.
Pole `version` v těle `PUT` funguje dál (`409`); když klient pošle obojí a hodnoty si odporují, dostane `400`.

### Týdně se opakující úkol

`POST /api/todos/repeat` přijme běžná pole úkolu (`userId`, `title`, `description`, `priority`) a navíc:

- `firstDueAtUtc` – termín prvního výskytu ve formátu ISO 8601, např. `2026-10-26T09:00:00Z`;
  hodnota bez časové zóny se bere jako UTC,
- `repeatCount` – počet **dalších** opakování po prvním výskytu, 1–52.

`repeatCount: 3` tedy vytvoří čtyři úkoly, každý o sedm dní později. Odpověď `201 Created`
obsahuje všechny výskyty seřazené podle termínu, hlavička `Location` odkazuje na první z nich.
Při chybě ve vstupu vrátí API `400 Bad Request` a nevytvoří žádný úkol.

Výskyty jsou samostatné úkoly, ne trvalé pravidlo opakování: dokončení nebo smazání jednoho
se ostatních nedotkne. Každý úkol má v odpovědi pole `dueAtUtc`; úkoly založené přes
`POST /api/todos` bez `dueAtUtc` termín nemají (`null`).


Pro čtení úkolů v lokálním vývoji je k dispozici také [MCP](docs/mcp.md).

## Swagger

Dokument OpenAPI 3.1 generuje vestavěná knihovna .NET 10 (`Microsoft.AspNetCore.OpenApi`)
a vystavuje ho na `/openapi/v1.json` a ve formátu YAML na `/openapi/v1.yaml`.
Balíček `Swashbuckle.AspNetCore.SwaggerUI` nad ním přidává jen interaktivní uživatelské
rozhraní na `/swagger` – druhý generátor dokumentu se tedy nepoužívá.

Popisy operací a vlastností ve Swaggeru pocházejí z XML komentářů v kódu;
proto mají všechny tři projekty zapnuté `<GenerateDocumentationFile>`.
Jak se dokument generuje, na co si dát pozor a co ověřují testy, popisuje
[docs/openapi.md](docs/openapi.md).

Swagger je zapnutý v prostředí Development a vypnutý v Production.
Přepnout ho lze nastavením nebo proměnnou prostředí:

```jsonc
// appsettings.json
"Swagger": { "Enabled": true }
```

```bash
# například při spuštění kontejneru
ASPNETCORE_ENVIRONMENT=Production Swagger__Enabled=true dotnet UAI.ZeroVP.API.dll
```

### Rychlý test

```bash
curl http://localhost:5258/api/todos
curl -X POST http://localhost:5258/api/todos \
  -H "Content-Type: application/json" \
  -d '{"userId":"jan.novak","title":"Napsat Dockerfile","priority":"High"}'
curl -X POST http://localhost:5258/api/todos/repeat \
  -H "Content-Type: application/json" \
  -d '{"userId":"jan.novak","title":"Týdenní report","firstDueAtUtc":"2026-10-26T09:00:00Z","repeatCount":3}'
curl http://localhost:5258/api/info
```

## Bezpečnostní kontroly

Každý build hlídá zranitelné NuGet balíčky (NuGet Audit) a bezpečnostní pravidla
analyzátorů .NET. Workflow `Security` v GitHub Actions k tomu přidává hledání tajných
údajů (gitleaks), CodeQL a kontrolu závislostí v pull requestech. Stejné kontroly
lze spustit lokálně:

```bash
./scripts/security-scan.sh
```

Podrobnosti v [docs/security-scanning.md](docs/security-scanning.md).

## Poznámka ke kódování

Zdrojové soubory jsou uloženy jako **UTF-8 s BOM**. Bez BOM dekóduje kompilátor C#
na Windows zdrojový kód systémovou ANSI kódovou stránkou a diakritika v řetězcích
se rozbije. Pravidlo hlídá `.editorconfig` (`charset = utf-8-bom`).


## Docker

Pro sestavení obrazu a spuštění tří instancí API použijte z kořene
repozitáře:

```bash
docker compose up --build -d
```

Instance jsou dostupné na portech 5001, 5002 a 5003. Sdílejí společné
úložiště úkolů a každá instance zapisuje do vlastního logovacího souboru.

Podrobnosti o spuštění, konfiguraci, svazcích a zastavení kontejnerů
jsou v [docs/docker.md](docs/docker.md).

## Automatizované testy

Projekt používá xUnit a .NET 10. Celou sadu testů lze spustit
z kořene repozitáře:

```bash
dotnet test UAI.ZeroVP.sln --configuration Release
```

Testy ověřují validaci DTO, obě implementace úložiště, kontrolery,
HTTP API, perzistenci, OpenAPI, MCP, kontrolu zdraví a omezení počtu požadavků.

Stejnou konfiguraci Release používá také workflow `CI` v GitHub Actions.

Dva výkonnostní testy jsou ve výchozím nastavení přeskočeny.
Spouštějí se pouze při nastavení proměnné prostředí
`RUN_PERFORMANCE_TESTS=true`. Běží nad výchozím úložištěm (souborem JSON),
viz [docs/api-performance.md](docs/api-performance.md).

Workflow `CI` kontroluje i formátování: `dotnet format UAI.ZeroVP.sln --verify-no-changes`.

## Projektová dokumentace

| Oblast | Dokumentace |
|---|---|
| OpenAPI a Swagger | [docs/openapi.md](docs/openapi.md) |
| MCP server | [docs/mcp.md](docs/mcp.md) |
| Docker | [docs/docker.md](docs/docker.md) |
| Paralelní spuštění instancí | [docs/multiple-instances.md](docs/multiple-instances.md) |
| Perzistence dat | [docs/persistence.md](docs/persistence.md) |
| Perzistentní logování | [docs/persistent-logging.md](docs/persistent-logging.md) |
| Výkonnost API | [docs/api-performance.md](docs/api-performance.md) |
| Bezpečnostní kontroly | [docs/security-scanning.md](docs/security-scanning.md) |
| Pravidla AI agentů | [SOUL.md](SOUL.md) |
| Automatizovaná AI kontrola kódu | [docs/csharp-review.md](docs/csharp-review.md) |
| Benchmark AI agentů | [docs/benchmark.md](docs/benchmark.md) |
| Evaluace issue-to-PR | [docs/issue-to-pr.md](docs/issue-to-pr.md) |
| Technická a evaluační zpráva | [docs/report/issue-to-pr-report.md](docs/report/issue-to-pr-report.md) |

## Reliability contracts

A successful file save exposes a complete replacement to the next cooperating reader;
host/power-loss durability is not verified. Corrupt or unsupported records are moved to
unique, non-overwriting backups and the store resets. Legacy missing userId/version and
empty lists remain supported. Manual edits require stopping instances or using the same
lock. Local NTFS/ext4 and local Docker volumes are the supported deployment model.

Optional create/update `dueAtUtc` accepts a date-time string or null. Required
`firstDueAtUtc` rejects null. Completing an already completed task returns it without
changing its version, completion time, or audit time. Normal PUT retains its save semantics.

When `RateLimiting:Enabled=true`, `RateLimiting:PermitLimit` and
`RateLimiting:WindowSeconds` must both be positive integers; invalid values fail startup.
Disabled limiting ignores these bounds. `/health` checks a storage read, not write access,
limiter behavior or durability; synchronous filesystem I/O is not forcibly cancellable.
