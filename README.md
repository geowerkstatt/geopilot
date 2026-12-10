[![CI](https://github.com/GeoWerkstatt/geopilot/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/GeoWerkstatt/geopilot/actions/workflows/ci.yml) [![Release](https://github.com/GeoWerkstatt/geopilot/actions/workflows/release.yml/badge.svg)](https://github.com/GeoWerkstatt/geopilot/actions/workflows/release.yml) [![Latest Release](https://img.shields.io/github/v/release/GeoWerkstatt/geopilot)](https://github.com/GeoWerkstatt/geopilot/releases/latest) [![License](https://img.shields.io/github/license/GeoWerkstatt/geopilot)](https://github.com/GeoWerkstatt/geopilot/blob/main/LICENSE)

# geopilot

geopilot ist ein benutzerfreundliches Tool für das Liefern und Validieren von Geodaten. Es ermöglicht das Hochladen von Geodaten in verschiedenen Formaten und überprüft sie auf Einhaltung geltender Standards. Anwender können ihre hochgeladenen und validierten Daten abgeben um diese für die Weiterverarbeitung bereit zu stellen. Mit geopilot wird der Prozess der Geodatenverarbeitung für eine reibungslose und zuverlässige Datenübermittlung optimiert.

Die Dokumentation zu [Pipelines](./GLOSSARY.md#pipeline), den mitgelieferten Prozessoren und dem Plugin-System liegt unter [`docs/`](./docs/README.md). Die Begriffe, wie wir sie in Issues, Specs, Reviews und im Code verwenden, stehen in [`GLOSSARY.md`](./GLOSSARY.md).

## Einrichten der Entwicklungsumgebung

Folgende Komponenten müssen auf dem Entwicklungsrechner installiert sein:

✔️ Git  
✔️ Docker  
✔️ Visual Studio 2026 (Erweiterungen ASP.NET & web dev, Node.js development, Container dev tools)

Für die Formatierung wird ESLint verwendet. Dazu im Visual Studio unter `Options/Text Editor/Javascript/Linting/General` _Enable ESLint_ auf `true` setzen, resp. im VS Code die _ESLint_-Extension installieren.

### Starten der Applikation (Lokal) 🚀

- Vor dem ersten Start oder bei Änderungen in den Packages muss in _Geopilot.Frontend_ manuell `npm install` ausgeführt werden.

- Damit die Applikation mit HTTPS funktioniert, muss ein lokales dev-cert erstellt werden. Dieses wird durch das npm Script `predev` vor dem Start automatisch erstellt. Sollte dies nicht funktionieren, kann mit folgendem Befehl ein Zertifikat manuell erstellt und vertraut werden: `dotnet dev-certs https --trust`. HTTPS muss verwendet werden, damit die STAC-Urls korrekt funktionieren und so der STAC-Browser wie in einer produktiven Umgebung verwendet werden kann.

- Für Abhängigkeiten aus der GitHub NuGet Registry wird ein GitHub Account und ein [Personal Access Token](https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/managing-your-personal-access-tokens) mit `packages:read`-Berechtigung benötigt. Diese Zugangsdaten werden an zwei voneinander unabhängigen Stellen gebraucht:

  Für den Restore auf dem Host:
  ```bash
  dotnet nuget update source github-geowerkstatt --username "<GitHub Benutzername>" --password "<GitHub PAT mit packages:read Berechtigung>" --store-password-in-clear-text
  ```

  Für den Build des Containers `seed`, den Visual Studio beim Start mitbaut, zusätzlich als `GITHUB_ACTOR` und `GITHUB_TOKEN` in einer `.env`-Datei im Projektstamm, wie in der [Beispiel-Datei](.env.example) gezeigt. Fehlt sie, scheitert der Restore im Container an den fehlenden Zugangsdaten und der Build bricht ab. Visual Studio meldet davon nur `DT1001`; die eigentliche Fehlermeldung zeigt `docker compose build seed`.

- Das Projekt kann mit dem Launch Profile "Development" gestartet werden.
  
  ℹ️ Beim Start hält Visual Studio im Frontend wegen Fetch-Errors, während die API selbst noch am starten ist. Das kann in Visual Studio über `Debug → Windows → Exception Settings → JavaScript Exceptions → Uncaught Exceptions` deaktiviert werden.

- Die Testdaten für die lokale Entwicklung erzeugt das Projekt _Geopilot.Api.SeedData_. Es läuft als Container `seed` mit, sobald die Docker-Umgebung hochfährt, unabhängig davon welches Startprojekt in Visual Studio gewählt ist. Der Seed wartet, bis die Migrationen angewendet sind, und legt Daten nur in einer noch leeren Datenbank an. Ausgeliefert wird das Projekt nicht, es ist bewusst keine Abhängigkeit der API.

  Wer sich anmeldet, bevor der Container fertig ist, legt damit die erste Benutzerzeile an, und der Seed überspringt die Datenbank danach dauerhaft. Fehlen die Testdaten, zeigt `docker compose logs seed` den Grund.

  Um die Testdaten neu zu erzeugen, muss das Datenbank-Volume verworfen werden:
  ```bash
  docker compose down -v
  ```

  Alternativ kann der Seed direkt vom Host aufgerufen werden, sofern die Datenbank bereits migriert ist:
  ```bash
  dotnet run --project src/Geopilot.Api.SeedData
  ```

  Abweichende Verbindungsangaben können als Argument oder über die Umgebungsvariable `ConnectionStrings__Context` gesetzt werden.

### Starten der Applikation (Docker Compose) 🐳

Das Projekt unterstützt das Starten der Applikation mit Docker Compose, um einer produktiven Umgebung möglichst nahe zu kommen. Um HTTPS zu unterstützen, benötigt es ein vertrautes dev-cert sowie ein Export dessen im PEM-Format. Diese werden im [docker-compose.yml](./docker-compose.yml) korrekt geladen. Setup ist nachfolgend beschrieben. Die Applikation ist danach unter [https://localhost:5173](https://localhost:5173) erreichbar.

Zum Erstellen des geopilot-Images werden Zugangsdaten benötigt, um Abhängigkeiten aus der GitHub NuGet Registry herunterzuladen.
Dazu muss der GitHub Benutzername als `GITHUB_ACTOR` und ein [Personal Access Token](https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/managing-your-personal-access-tokens) mit `packages:read`-Berechtigung als `GITHUB_TOKEN` über die Umgebungsvariablen oder einer `.env`-Datei konfiguriert werden, wie in der [Beispiel-Datei](.env.example) gezeigt.

```bash
dotnet dev-certs https --trust
dotnet dev-certs https --export-path ".\certs\cert.pem" --no-password --format PEM
docker compose up -d
```

Der Service `seed` erzeugt dabei die Testdaten, sobald die API die Migrationen angewendet hat, und beendet sich danach.

Startet der Container ohne root (z.B. `docker run --user 1654` oder in OpenShift), überspringt der Entrypoint das Anpassen der Benutzerkennung und der Berechtigungen. Die Datenverzeichnisse `/downloads`, `/assets`, `/pipeline`, `/resources` und `/visualizations` gehören im Image dem Benutzer `app` (UID 1654) und der Gruppe 0. Ohne Mount sind sie deshalb für diesen Benutzer und für jede UID mit GID 0 beschreibbar. Werden Verzeichnisse oder Volumes darüber gemountet, muss die Plattform sie für die laufende UID oder GID beschreibbar machen (in Kubernetes z.B. mit `fsGroup`).

### Pipeline-Konfiguration

geopilot verwendet eine YAML-Konfigurationsdatei, um den Validierungs- und Lieferprozess als [Pipeline](./GLOSSARY.md#pipeline) zu definieren. Diese Datei beschreibt die verfügbaren Prozesse (z.B. INTERLIS-Validierung), deren Konfiguration sowie die Schritte, die bei einer Datenlieferung ausgeführt werden. Ein Beispiel befindet sich unter [`src/Geopilot.Api/PipelineDefinitions/basicPipeline.yaml`](./src/Geopilot.Api/PipelineDefinitions/basicPipeline.yaml).

Das Format der Definition, die mitgelieferten Prozessoren und das Plugin-System sind in der [Pipeline-Dokumentation](./docs/pipeline/Pipelines.md) beschrieben.

Der Pfad zur Pipeline-Konfiguration kann auf zwei Arten festgelegt werden:

- **Appsettings:** In den [Appsettings](./src/Geopilot.Api/appsettings.json) unter `Pipeline:Definition` (z.B. beim Betrieb ohne Docker).
- **Umgebungsvariable:** Über `Pipeline__Definition` (z.B. in der [docker-compose.yml](./docker-compose.yml)), welche den Wert aus den Appsettings überschreibt.

Beim Start mit Docker Compose wird die YAML-Datei als Volume in den Container gemountet und der Pfad per Umgebungsvariable gesetzt:

```yaml
environment:
  Pipeline__Definition: /pipelines/pipelines.yaml
volumes:
  - ./src/Geopilot.Api/PipelineDefinitions/basicPipeline.yaml:/pipelines/pipelines.yaml:ro
```

> **Wichtig:** Der Pfad in der Umgebungsvariable `Pipeline__Definition` und der Mount-Pfad in `volumes` müssen übereinstimmen. Bei einer Umbenennung oder Verschiebung der YAML-Datei müssen beide Stellen entsprechend angepasst werden.

### Schema der Pipeline-Definition

Das JSON-Schema [`docs/pipeline/pipeline-definition.schema.json`](./docs/pipeline/pipeline-definition.schema.json) hilft im Editor beim Schreiben einer Pipeline-Definition, siehe [Schreibhilfe im Editor](./docs/pipeline/Pipelines.md#schreibhilfe-im-editor). Der Test `PipelineDefinitionSchemaTest` erzeugt es aus den Konfigurationsklassen unter `src/Geopilot.Pipeline/Config` und aus den Prozessen und Kanälen von geopilot. Die Hover-Texte stehen in [`PipelineDefinitionHoverTexts.cs`](./tests/Geopilot.Pipeline.Test/PipelineDefinitionHoverTexts.cs).

Wenn sich eine Konfigurationsklasse ändert oder ein Prozess oder Kanal dazukommt, schlägt der Test fehl, bis das Schema nachgeführt ist:

1. Den Test lokal laufen lassen:
   ```bash
   dotnet test tests/Geopilot.Pipeline.Test --filter PipelineDefinitionSchemaTest
   ```
2. Wenn ein Hover-Text fehlt, nennt der Test den Schlüssel. Den Text in `PipelineDefinitionHoverTexts.cs` ergänzen und den Test wiederholen.
3. Wenn das Schema abweicht, schreibt der Test es neu und schlägt einmal fehl. Der nächste Lauf ist grün.
4. Das neue Schema via Git committen.

### URLs Entwicklungsumgebung 🔗

| URL                    | Project                                       | Reverse Proxy                                                             |
| ---------------------- | --------------------------------------------- | ------------------------------------------------------------------------- |
| https://localhost:5173 | Geopilot.Frontend                             | `/api` und `/browser` zu https://localhost:7443                           |
| https://localhost:7443 | Geopilot.Api                                  | `/browser` zu http://localhost:8080 (der `/browser`-Prefix wird entfernt) |
| https://localhost:5173 | Geopilot.Api (in docker-compose mit Frontend) | `/browser` zu http://localhost:8080 (der `/browser`-Prefix wird entfernt) |
| http://localhost:8080  | stac-browser (in docker-compose)              | -                                                                         |
| http://localhost:3001  | PgAdmin (in docker-compose)                   | -                                                                         |
| http://localhost:8333  | SeaweedFS S3 Storage (in docker-compose)      | -                                                                         |
| https://localhost:10000 | Azurite Blob Storage (in docker-compose)      | -                                                                         |
| http://localhost:3310  | ClamAV clamd (in docker-compose)               | -                                                                         |
| http://localhost:4011  | Keycloak Server Administration                | -                                                                         |
| http://localhost:8025  | Mailpit, fängt die Mails ab (in docker-compose) | -                                                                       |
| http://localhost:8026  | Mailpit mit STARTTLS und Anmeldung für die Tests (in docker-compose) | -                                                  |
| http://localhost:5555  | ilitools-wrapper service                      | -                                                                         |

Das Auth-Token wird als Cookie im Frontend gespeichert und über den Reverse Proxy (in `vite.config.js`) ans API zur Authentifizierung weitergegeben.
Der STAC Browser ist über https://localhost:5173/browser erreichbar. Ohne Anmeldung zeigt er nur Mandate, deren STAC-Zugriff auf _Öffentlich_ steht (im Seed das öffentliche Mandat); angemeldete Administratoren sehen über das Cookie alle Mandate.
Eine [Lieferung](./GLOSSARY.md#lieferung) erscheint dort erst, wenn ihr [Löschfenster](./GLOSSARY.md#löschfenster) geschlossen ist (siehe [Löschen von Lieferungen](#löschen-von-lieferungen)): mit `appsettings.Development.json` nach Mitternacht, im Docker-Compose-Stack nie.

### Debugging 🪲

Das Debugging sollte nun sowohl für das Geopilot.Frontend in JavaScript als auch für Geopilot.Api in C# funktionieren.

PgAdmin kann für eine Analyse der Datenbank verwendet werden und ist unter [localhost:3001](http://localhost:3001/) verfügbar.

## Frontend-Entwicklung (Best Practices)

Beim Arbeiten im [Geopilot.Frontend](./src/Geopilot.Frontend/) gelten folgende Konventionen. Sie sorgen für ein einheitliches Erscheinungsbild und verhindern, dass die CI fehlschlägt.

### Komponenten wiederverwenden

- Zuerst [`src/components`](./src/Geopilot.Frontend/src/components/) prüfen und vorhandene Komponenten wiederverwenden, statt neue zu bauen.
- MUI Material Komponenten und Icons überall dort einsetzen, wo es in `src/components` keine Alternative gibt.
- Für Buttons und Formularfelder immer die lokalen Komponenten verwenden:
  - Buttons: `Button` und `IconButton` aus [`components/buttons.tsx`](./src/Geopilot.Frontend/src/components/buttons.tsx) (nicht das MUI `Button`).
  - Formularfelder: `FormInput` (Textfield), `FormSelect` (Select), `FormAutocomplete` (Autocomplete) und `FormCheckbox` (Checkbox) aus [`components/form`](./src/Geopilot.Frontend/src/components/form/).

### Layout und Markup

- Wo sinnvoll vordefinierte [`styledComponents`](./src/Geopilot.Frontend/src/components/styledComponents.ts) verwenden.
- Kein `<Box display="flex" />`, ausser es gibt einen wirklich guten Grund. Stattdessen `<Stack />` verwenden.
- Keine Standard-HTML-Tags wie `div`, `span`, `button` etc., ausser es gibt einen wirklich guten Grund. Stattdessen MUI-Komponenten wie `Box`, `Stack`, `Typography` oder die eigenen Buttons `Button` bzw. `IconButton` verwenden.
- Margins, Paddings und BorderRadius aus `theme.spacing` ableiten.

### Farben

- Ausschliesslich Farben aus der Theme-Palette verwenden (`theme.palette`), keine Hex-Werte im Code.
- Fehlt eine benötigte Farbe, einen neuen Eintrag in [`appPalette.ts`](./src/Geopilot.Frontend/src/appPalette.ts) ergänzen und diesen verwenden.

### Grössen

- Für Schriftgrössen (und Grössen generell) rem verwenden, damit die Oberfläche mit der Schriftgrösseneinstellung des Browsers skaliert. Das ist für die Barrierefreiheit wichtig.
- Keine `rem`-Literale hartcodieren, sondern den Wert in Pixeln über die Hilfsfunktion `px2rem()` in [`appTheme.ts`](./src/Geopilot.Frontend/src/appTheme.ts) ausdrücken (z. B. `px2rem(16)` statt `"1rem"`). In Pixeln zu denken hält den Code lesbar, während trotzdem rem ausgegeben wird.
- Jede `fontSize` muss über `px2rem()` laufen: kein roher `px`-String (`"16px"`) und keine blosse Zahl (`16`). MUI-Icon-Grössentokens (`fontSize="small"`, `"inherit"`, ...) sind keine CSS-Grössen und ausgenommen.
- Die ESLint-Regel `local-rules/require-px2rem` setzt beides durch.

### Vor dem Commit

Die CI schlägt bei Typ- oder Lint-Warnungen fehl sowie bei ungenutztem Code oder ungenutzten Exports. Diese Probleme idealerweise vor dem Commit beheben:

```bash
cd src/Geopilot.Frontend
npm run build   # muss ohne Fehler durchlaufen
npm run lint    # muss ohne Warnungen durchlaufen (--max-warnings 0)
npm run knip    # muss ohne Findings durchlaufen
```

### OpenAPI Codegen

Die TypeScript-Typen für das geopilot API werden automatisch aus der OpenAPI-Spezifikation generiert.
`types.gen.ts` wird durch das Tool überschrieben und im Workflow gegen die aktuelle API geprüft.

**Konfiguration:** [`src/Geopilot.Frontend/openapi-ts.config.ts`](./src/Geopilot.Frontend/openapi-ts.config.ts)

**Workflow bei API-Änderungen:**

1. .NET API und Frontend oder den geopilot Docker Container lokal starten
2. OpenAPI-Spec aktualisieren und Typen neu generieren:
   ```bash
   cd src/Geopilot.Frontend
   npm run openapi # lädt swagger.json vom laufenden Server und generiert types.gen.ts
   ```
3. Generiertes File [`src/Geopilot.Frontend/src/api/generated/types.gen.ts`](./src/Geopilot.Frontend/src/api/generated/types.gen.ts) via Git committen.

## Cypress Tests

Die Cypress Tests können mit `npm run cy` oder `npm run test` gestartet werden. Sie werden zudem automatisch in der CI/CD Pipeline ausgeführt. Die Testergebnisse stehen im Log des Workflow-Laufs; schlägt ein Test fehl, hängen seine Screenshots als Artefakt am Lauf.

## Health Check API

Für das Monitoring im produktiven Betrieb steht unter `https://<host>:<port>/health` eine Health Check API zur Verfügung. Anhand der Antwort _Healthy_ (HTTP Status Code 200), resp. _Unhealthy_ (HTTP Status Code 503) kann der Status der Applikation bspw. mit cURL abgefragt werden.

```bash
curl -f https://<host>:<port>/health || exit 1;
```

Der Health Check ist auch im Docker Container integriert und kann ebenfalls über eine Shell abgefragt werden.

```bash
docker inspect --format='{{json .State.Health.Status}}' container_name
```

Für Kubernetes gibt es zwei weitere Endpunkte, beide ohne Anmeldung:

| Endpunkt | Prüft | Verwendung |
| --- | --- | --- |
| `/health/live` | nichts, nur dass der Prozess antwortet | Liveness- und Startup-Probe |
| `/health/ready` | Datenbank, Datenverzeichnisse, im Direct-Upload-Modus das Upload-Verzeichnis | Readiness-Probe |
| `/health` | alles, wie bisher | Docker `HEALTHCHECK`, Monitoring |

Die Datenbank gehört nie in die Liveness-Probe: Eine kurze Störung würde den Pod neu starten, und mit ihm alle laufenden Validierungen abbrechen. Die Startup-Probe zeigt auf `/health/live`, weil Migrationen, das Laden der Plugins und die Prüfung der [Pipeline-Definition](./GLOSSARY.md#pipeline) vor dem Start des Webservers laufen. `/health/ready` antwortet als JSON mit dem Status jeder Prüfung; fehlt ein Datenverzeichnis, nennt die Antwort dessen Konfigurationsschlüssel (z.B. `Storage:AssetsDirectory`), den Pfad nur das Log.

Beim Start legt geopilot fehlende Datenverzeichnisse an und schreibt in jedes eine Probedatei, in `Storage:ResourcesDirectory` wird nur gelesen. Gelingt das nicht, etwa weil ein Volume dem falschen Benutzer gehört, bricht der Start mit dem Namen des Verzeichnisses ab.

## Neue Version erstellen

Ein neuer GitHub _Pre-release_ wird bei jeder Änderung auf [main](https://github.com/GeoWerkstatt/geopilot) [automatisch](./.github/workflows/pre-release.yml) erstellt. In diesem Kontext wird auch ein neues Docker Image mit dem Tag _:edge_ erstellt und in die [GitHub Container Registry (ghcr.io)](https://github.com/geowerkstatt/geopilot/pkgs/container/geopilot) gepusht. Der definitive Release erfolgt, indem die Checkbox _Set as the latest release_ eines beliebigen Pre-releases gesetzt wird. In der Folge wird das entsprechende Docker Image in der ghcr.io Registry mit den Tags (bspw.: _:v1.2.3_ und _:latest_) [ergänzt](./.github/workflows/release.yml).

## Authentifizierung

Fürs Login auf geopilot wird ein Identity Provider mit OpenID Connect (OIDC) vorausgesetzt.
Der verwendete OAuth2 Flow ist _Authorization Code Flow with Proof Key for Code Exchange (PKCE)_.

### Token

Zur Authentifizierung aus dem Frontend wird das ID-Token und aus dem Swagger UI das Access-Token verwendet.
Dabei wird geprüft, dass das Token von der angegebenen Authority ausgestellt wurde (`iss` Claim) und für die Client-Id gültig ist (`aud` Claim).
Zusätzlich werden folgende Claims im Token vorausgesetzt: `sub`, `email` und `name`.
Diese werden beispielsweise bei den [OIDC Scopes](https://openid.net/specs/openid-connect-core-1_0.html#ScopeClaims) `openid`, `profile` und `email` mitgeliefert.

### Maschinen-Clients

Für die [maschinelle Lieferung](./docs/MaschinelleLieferung.md) authentifizieren sich Clients mit Client Credentials beim selben Identity Provider. Von ihrem Token verlangt geopilot nur `iss`, `aud` und `sub`; `email` und `name` braucht es nicht, weil ein Client kein Benutzer ist und die Weboberfläche nicht erreicht. Bei opaken Tokens nimmt geopilot die Kennung aus der Introspection-Antwort, aus `sub` oder ersatzweise aus `client_id`. Für eine registrierte Kennung fragt geopilot in beiden Formaten keine Userinfo ab. Registriert wird ein Client mit seinem `sub` in der Verwaltung unter _Maschinen-Clients_, seine Zugangsdaten verwaltet der Identity Provider. In der [Entwicklungsumgebung](./config/realms/keycloak-geopilot.json) ist der Service Account des Keycloak-Clients `geopilot-api` als Maschinen-Client geseedet; sein Token trägt die Audience über den Default-Scope `geopilot.api`.

### Pflicht-Claims

Mit `Auth:RequiredClaims` verlangt geopilot bestimmte Claims[^1] mit einem exakten Wert, zum Beispiel den Tenant bei Entra (`tid`) oder die Organisation bei ZITADEL (`urn:zitadel:iam:user:resourceowner:id`). Bei JWT prüft geopilot das Access-Token direkt, bei opaken Tokens die Introspection-Antwort. Diese Prüfung gilt für Personen und für Maschinen-Clients.

Der Vergleich unterscheidet Gross- und Kleinschreibung. Ein Claim muss genau einen Textwert enthalten; Zahlen, Wahrheitswerte (Boolean) und Claims mit mehreren Werten schlagen immer fehl. Deshalb eignet sich `Auth:RequiredClaims` nicht für Rollen oder Gruppen. Fehlt ein Pflicht-Claim oder weicht sein Wert ab, antwortet die API mit 401 und legt keinen Benutzer an. geopilot schreibt dann eine Warnung mit dem Claim-Namen ins Log. Ohne Eintrag prüft geopilot keine zusätzlichen Claims.

`Auth:RequiredClaims` erwartet eine Liste, damit Claim-Namen auch Doppelpunkte enthalten können:

```json
"RequiredClaims": [
  { "Name": "urn:zitadel:iam:user:resourceowner:id", "Value": "123456789" }
]
```

Die zugehörigen Umgebungsvariablen heissen `Auth__RequiredClaims__0__Name` und `Auth__RequiredClaims__0__Value`. geopilot startet nicht, wenn `Auth:RequiredClaims` keine gültige Liste ist, `Name` oder `Value` fehlt oder ein Claim-Name doppelt vorkommt.

### Redirect URIs

Als erlaubte Redirect URIs müssen für das Login aus dem Frontend `https://<app-domain>` und aus Swagger UI `https://<app-domain>/swagger/oauth2-redirect.html` angegeben werden.
_([Entwicklungsumgebung](./config/realms/keycloak-geopilot.json): `https://localhost:5173` und `https://localhost:7443/swagger/oauth2-redirect.html`)_

### Swagger UI

Abhängig vom Identity Provider wird die Audience (`aud` Claim) im Access-Token automatisch gesetzt, sofern ein passender Scope verwendet wird.
Swagger UI verwendet dieselbe Client-Registrierung (`PublicClientId`) wie das Frontend.
Die benötigten Scopes können in den Appsettings unter `SwaggerAdditionalScopes` gesetzt werden, um diese im Swagger UI zur Auswahl anzuzeigen.
Ohne diesen Scope wird das Access-Token möglicherweise ohne oder für eine andere Audience ausgestellt.

In der [Entwicklungsumgebung](./config/realms/keycloak-geopilot.json) wird die Audience stattdessen mit einem Keycloak Protocol Mapper festgelegt.

### Opaque Access Tokens (RFC 7662)

`Auth:AccessTokenFormat` steuert die Token-Validierung (`Jwt` oder `Opaque`, Standard: `Jwt`).

Im Modus `Opaque` validiert die API Tokens über Introspection (RFC 7662) und benötigt:

- `Auth:IntrospectionUrl`: URL des `introspection_endpoint`.
- `Auth:IntrospectionAuthMethod`: `ClientSecretBasic` wenn Basic Auth oder `ClientSecretPost` wenn via Form-Data authentifiziert.
- `Auth:ConfidentialClientId`: Client-ID des Confidential Clients.
- `Auth:ConfidentialClientSecret`: Client-Secret des Confidential Clients.
- `Auth:UserInfoUrl`: URL des `userinfo_endpoint` (liefert `email` und `name` einer Person; für einen registrierten Maschinen-Client wird er nicht abgefragt).

Die API prüft `active: true`. RFC 7662 definiert `active` als einziges Pflichtfeld der Introspection-Antwort, alle weiteren Felder sind optional. Ist `Auth:Audience` konfiguriert, muss die Antwort das Feld `aud` mit diesem Wert enthalten. Fehlt `aud` oder weicht der Wert ab, lehnt die API das Token ab. Ist `Auth:Audience` leer, prüft die API keine Audience und akzeptiert jedes aktive Token des Identity Providers, auch Tokens, die für andere Clients ausgestellt wurden. In diesem Fall muss der Identity Provider die Introspection auf Tokens beschränken, die für den konfigurierten Confidential Client ausgestellt wurden. Die Kennung des Tokens nimmt die API aus der Introspection-Antwort: aus `sub`, ersatzweise aus `client_id`. Fehlen beide, gilt für eine Person die Kennung aus der Userinfo-Antwort; erst wenn auch die keine Person beschreibt, lehnt die API das Token ab.

### Appsettings

Folgende Appsettings können definiert werden (Beispiel aus [appsettings.Development.json](./src/Geopilot.Api/appsettings.Development.json) für die Entwicklungsumgebung):

```json5
"Auth": {
    // General auth options
    "AccessTokenFormat": "Jwt", // Token format: "Jwt" (default) or "Opaque"
    "Authority": "http://localhost:4011/realms/geopilot", // Token issuer (required)
    "PublicClientId": "geopilot-client", // Frontend client id (required)
    "Audience": "geopilot-api", // Access_Token audience (required for Jwt, optional for Opaque: when set, the introspection response must contain a matching aud)
    "Scope": "openid profile email geopilot.api", // Full scope a client application needs to send as to configure access and id tokens correctly
    "RequiredClaims": [], // List of { "Name", "Value" } claims every access token must contain (default: none, see Pflicht-Claims)

    // Opaque token options (required when AccessTokenFormat is Opaque)
    "IntrospectionUrl": "http://localhost:4011/realms/geopilot/protocol/openid-connect/token/introspect",
    "IntrospectionAuthMethod": "ClientSecretBasic", // ClientSecretBasic or ClientSecretPost
    "ConfidentialClientId": "geopilot-api",
    "ConfidentialClientSecret": "<secret from environment or vault>",
    "UserInfoUrl": "http://localhost:4011/realms/geopilot/protocol/openid-connect/userinfo",
    "UserNameClaims": [ "name" ], // Userinfo claims joined with a space to form the displayed name (default: ["name"], e.g. ["givenname", "surname"])

    // Swagger UI auth options
    "ApiOrigin": "https://localhost:7443", // Swagger UI origin (required)
    "AuthorizationUrl": "http://localhost:4011/realms/geopilot/protocol/openid-connect/auth", // OAuth2 login URL
    "TokenUrl": "http://localhost:4011/realms/geopilot/protocol/openid-connect/token", // OAuth2 token URL
    "SwaggerAdditionalScopes": "<custom app scope>"
}
```

Falls die `AuthorizationUrl` und/oder `TokenUrl` nicht definiert sind, wird im Swagger UI die OpenID Konfiguration der Authority (`<authority-url>/.well-known/openid-configuration`) geladen und alle vom Identity Provider unterstützten Flows angezeigt.

Den Namen einer Person bildet die API aus den Claims in `Auth:UserNameClaims` (Standard: `["name"]`). Mehrere Claims werden mit einem Leerzeichen verbunden, ein fehlender Claim wird übersprungen. Liefert ein Identity Provider kein `name`, etwa einer mit Anbindung an AGOV, setzt `["givenname", "surname"]` den Namen aus Vor- und Nachname zusammen. Liefert keiner der Claims einen Wert, meldet die API die Person nicht an. Die Einstellung gilt für beide Token-Formate.

### Datenbank-Migration

Die API wendet ausstehende Migrationen beim Start an. Starten mehrere Instanzen gleichzeitig, etwa zwei Pods während eines Rollouts, migriert eine nach der anderen, die zweite findet danach nichts mehr zu tun. Mit `Database:MigrateOnStartup=false` (Umgebungsvariable `Database__MigrateOnStartup`, Standard `true`) startet die API ohne Migrationsversuch. Die Migration muss dann vorher anderweitig laufen, etwa in einem eigenen Job; der Container `seed` wartet sonst vergeblich auf sie.

## Cloud Upload

Dateien werden über Presigned URLs direkt in einen Object Storage hochgeladen. Die Standardimplementierung verwendet Azure Blob Storage, möglich ist auch ein S3-kompatibler Storage. In der Entwicklung läuft [SeaweedFS](https://github.com/seaweedfs/seaweedfs) als S3-Storage und [Azurite](https://github.com/Azure/Azurite) als Emulator für Azure. Für die Virenprüfung wird optional [ClamAV](https://www.clamav.net/) unterstützt.

Der Upload ist von der [Verarbeitung](./GLOSSARY.md#verarbeitung) entkoppelt: `POST /api/v2/upload` erstellt eine Upload-Session und liefert Presigned URLs, über welche die Dateien direkt in den Object Storage hochgeladen werden. Die Upload-Session steht in der Datenbank und übersteht einen Neustart der Applikation. Anschliessend startet `POST /api/v2/processing` mit der Upload-ID die Verarbeitung.

Die hochgeladenen Dateien bleiben im Object Storage und werden erst dann lokal materialisiert, wenn ein Pipeline-Schritt sie tatsächlich liest; danach wird die lokale Kopie wiederverwendet. Eine Verarbeitung startet damit ohne auf den gesamten Upload zu warten, und Dateien, die ein Matcher wegfiltert, werden während des Laufs nicht geholt. Die Blobs eines Uploads werden gelöscht, sobald der Lauf endet, bei einem lieferbaren Lauf nach dem [Staging](./GLOSSARY.md#staging) der Lieferdateien. Gestaged wird nur ein Lauf, den jemand abgeben darf: Wer ihn startet, ist Mitglied einer Organisation des Mandats, und das Mandat nimmt [Lieferungen](./GLOSSARY.md#lieferung) an. Ein abgebrochener Lauf (Zeitüberschreitung oder Herunterfahren) behält die Blobs bis zum Ablauf des Uploads (`Upload:CleanupAgeHours`), weil er über die Daten nichts aussagt. Beim Herunterfahren dürfen laufende Verarbeitungen noch während `Processing:ShutdownDrainTimeout` zu Ende laufen (Vorgabe null, also sofortiger Abbruch); neue Verarbeitungen starten in dieser Zeit nicht mehr. Die Lieferung enthält genau die Dateien, die ein Schritt mit der `Delivery`-Output-Action taggt; eine durchgereichte Upload-Datei wird dabei als `PrimaryData` archiviert und spätestens bei dieser Ablage geholt. `Upload:CleanupAgeHours` muss länger sein als `Processing:JobRetention` plus `Processing:JobTimeout`, sonst warnt die Applikation beim Start.

`Processing:MaxConcurrentJobs` (Standard: 2) begrenzt, wie viele [Pipelines](./GLOSSARY.md#pipeline) eine Instanz gleichzeitig ausführt; weitere Verarbeitungen warten, bis ein Platz frei wird. Wie viele Verarbeitungen insgesamt angenommen werden, begrenzt `Upload:MaxActiveJobs` für alle Instanzen zusammen, weil jede wartende Verarbeitung ihren Upload hält. Eine Installation mit mehreren Instanzen belastet den ilitools-wrapper mit bis zu Instanzen × `MaxConcurrentJobs` Läufen.

`Processing:JobTimeout` (Standard: 30 Minuten) begrenzt die Dauer des Laufs einer Verarbeitung. Danach wartet geopilot nicht mehr auf den laufenden Schritt: Die Verarbeitung endet mit dem [Laufausgang](./GLOSSARY.md#laufausgang) `TimedOut`, und ihr Platz wird frei. Das gilt auch für einen Prozessor, der das `CancellationToken` nicht beachtet oder synchron blockiert. Ein solcher Prozessor rechnet weiter, bis er von selbst endet oder die Instanz neu startet. Er zählt nicht mehr gegen `MaxConcurrentJobs`, und für solche verlassenen Prozessoren gibt es kein Limit. Bis er endet, bleibt die Verarbeitung mit ihrem Arbeitsverzeichnis, und nach `Processing:JobRetention` warnt jeder Lauf des Aufräumdienstes im Log.

### Entwicklung

SeaweedFS, Azurite und ClamAV sind in der [docker-compose.yml](./docker-compose.yml) vorkonfiguriert. In der Entwicklung gehen die Uploads nach SeaweedFS (S3) auf `http://localhost:8333`. Azurite braucht es für die Tests von Azure. Für Uploads nach Azurite `Upload:Cloud:Provider` auf `AzureBlob` setzen. Im Container `geopilot` dafür `UPLOAD_PROVIDER=AzureBlob` und `UPLOAD_BLOB_ENDPOINT=https://localhost:10000` zusammen setzen. Azurite verwendet die gleichen HTTPS-Zertifikate wie die Applikation. ClamAV braucht beim ersten Start ca. 1-2 Minuten für Virendefinitionen.

```bash
docker compose up -d seaweedfs azurite clamav
```

### Konfiguration

`Upload:Backend` wählt, wohin hochgeladene Dateien geschrieben werden:

- **`Cloud` (Standard):** Der Browser lädt die Dateien über presigned URLs direkt in einen Object Storage. Die API sieht die Datei-Bytes nie. `Upload:Cloud:Provider` ist `AzureBlob` (Standard) oder `S3`.
- **`Direct`:** Die Dateien laufen über einen Upload-Endpunkt der API in ein lokales Verzeichnis. Für Installationen ohne Object Storage.

Die geteilten Einstellungen (`MaxFileSizeMB`, `MaxFilesPerJob`, `MaxJobSizeMB`, `MaxGlobalActiveSizeMB`, `MaxActiveJobs`, `UploadUrlExpiryMinutes`, `CleanupAgeHours`, `CleanupIntervalMinutes`, `RateLimitRequests`, `RateLimitWindowMinutes`) gelten in beiden Modi und werden direkt unter `Upload` konfiguriert. Veraltete, verwaiste und überdimensionierte Uploads werden automatisch durch den `UploadCleanupService` bereinigt. Es wird nur die Sektion des gewählten Backends gelesen und validiert.

**Cloud mit Azure:** Ohne `BucketName` und `ConnectionString` startet die Applikation nicht.

```json5
"Upload": {
    "Backend": "Cloud",
    "Cloud": {
        "Provider": "AzureBlob",
        "ConnectionString": "...",
        "BucketName": "uploads",
        "BlobEndpoint": "https://localhost:10000", // Öffentlicher Storage-Endpoint, wird der CSP (connect-src) hinzugefügt
        "AutoCreateContainer": false, // Nur für Entwicklung auf true setzen
        "AllowedOrigins": ["https://localhost:5173"] // CORS für Presigned-URL-Uploads
    }
},
"ClamAV": {
    "Enabled": true,
    "Host": "localhost",
    "Port": 3310
}
```

**Cloud mit S3:** Ohne `BucketName`, `ServiceUrl`, `Region`, `AccessKeyId` und `SecretAccessKey` startet die Applikation nicht. Die Schlüssel gehören in Umgebungsvariablen oder einen Vault. Mit `AllowedOrigins` muss der Provider CORS-Regeln auf dem Bucket unterstützen. Ohne `ForcePathStyle` steht der Bucket im Hostnamen der Upload-URL (`https://uploads.s3.example.com/...`). `BlobEndpoint` braucht dann diesen Host, sonst blockiert die CSP den Upload im Browser.

```json5
"Upload": {
    "Backend": "Cloud",
    "Cloud": {
        "Provider": "S3",
        "BucketName": "uploads",
        "BlobEndpoint": "https://s3.example.com", // Für die CSP (connect-src)
        "AllowedOrigins": ["https://geopilot.example.com"], // CORS-Regel des Buckets, beim Start gesetzt
        "S3": {
            "ServiceUrl": "https://s3.example.com",
            "Region": "...", // Gemäss Provider
            "AccessKeyId": "...",
            "SecretAccessKey": "...",
            "ForcePathStyle": true // Für die meisten S3-kompatiblen Provider nötig
        }
    }
}
```

**Direct:** Ohne `Directory` startet die Applikation nicht.

```json5
"Upload": {
    "Backend": "Direct",
    "Direct": {
        "Directory": "/uploads" // Gehört exklusiv dem Upload-Backend; kein Arbeitsverzeichnis einer Verarbeitung
    }
}
```

> [!WARNING]
> Im direkten Modus ist der Upload-Endpunkt **ohne Anmeldung erreichbar**, wie es die presigned URLs im Cloud-Modus sind (öffentliche Mandate erlauben anonyme Prüfungen). Wer die Applikation im Netz erreicht, kann Upload-Sessions eröffnen und bis zu den konfigurierten Limiten Dateien auf das Dateisystem schreiben. Eine Direct-Installation gehört deshalb nicht ungeschützt ins Internet: die vorgelagerte Absicherung (VPN, Reverse Proxy mit Authentisierung, IP-Beschränkung, Cloudflare) liegt in der Verantwortung der Installation.

Für den direkten Modus gilt:

- **Der Upload-Endpunkt prüft jede Anfrage gegen die Upload-Session:** er nimmt nur bei der Initiierung angemeldete Dateien an, das Schreibziel stammt aus der Session statt aus der URL, die Session läuft nach `UploadUrlExpiryMinutes` ab und der Inhalt muss der deklarierten Grösse entsprechen.
- **Die maximale Dateigrösse kommt aus `Upload:MaxFileSizeMB`.** Der Upload-Endpunkt hebt sein Request-Limit selbst auf die deklarierte Dateigrösse; alle übrigen Endpunkte behalten die globale Obergrenze von 100 MB pro Request. Ein vorgeschalteter Reverse Proxy bringt seine eigene Grössenbeschränkung mit und muss entsprechend konfiguriert werden.
- **Die Virenprüfung hängt wie im Cloud-Modus an `ClamAV:Enabled`** und läuft im Preflight, bevor eine Verarbeitung beginnt.
- **geopilot bewirtschaftet keinen Plattenschutz** für das Upload-Verzeichnis (keine Quota, kein Aufräumen bei Füllstand über die konfigurierte Bereinigung hinaus). Die Überwachung des Dateisystems gehört zur Infrastruktur der Installation.

In `docker-compose` wird der direkte Modus über Umgebungsvariablen konfiguriert, das Verzeichnis als Volume gemountet:

```yaml
environment:
  Upload__Backend: Direct
  Upload__Direct__Directory: /uploads
volumes:
  - ./uploads:/uploads
```

- **ClamAV deaktiviert (Standard):** Uploads werden ohne Virenprüfung verarbeitet. Pro Upload wird eine Warnung geloggt.
- **ClamAV aktiviert:** Virenprüfung vor der Verarbeitung.

## Mehrere Instanzen

Jede Instanz beantwortet den Status einer [Verarbeitung](./GLOSSARY.md#verarbeitung), liefert ihre Downloads und Visualisierungen aus und nimmt die Abgabe ihrer [Lieferung](./GLOSSARY.md#lieferung) an, auch wenn die Verarbeitung auf einer anderen Instanz läuft: Gelesen wird aus dem [Ausführungsprotokoll](./docs/Ausfuehrungsprotokoll.md) in der Datenbank. Ausgeführt wird eine Verarbeitung nur auf der Instanz, die sie angenommen hat. Mehr als eine Instanz setzt voraus:

- Download-, Visualisierungs- und Asset-Verzeichnis samt [Staging](./GLOSSARY.md#staging) (`Storage:DownloadDirectory`, `Storage:VisualizationDirectory`, `Storage:AssetsDirectory`) sind für alle Instanzen dieselben, über einen gemeinsamen Mount, im Direct-Modus auch das Upload-Verzeichnis (`Upload:Direct:Directory`). Jede Instanz braucht dagegen ihr eigenes Arbeitsverzeichnis der Pipeline (`Storage:PipelineDirectory`), nie ein gemeinsames: Das Aufräumen löscht darin jedes Verzeichnis einer Verarbeitung, die ihr Speicher nicht kennt.
- Der Rate-Limiter der Initiierung (`Upload:RateLimitRequests` pro `Upload:RateLimitWindowMinutes`) und `Processing:MaxConcurrentJobs` gelten pro Instanz: Zwei Instanzen nehmen bis zu doppelt so viele Initiierungen an und führen doppelt so viele Pipelines gleichzeitig aus.

Ob eine Verarbeitung noch läuft, sagt ein Heartbeat, den die ausführende Instanz alle 30 Sekunden in die Datenbank schreibt. Verglichen wird mit der Uhr der Datenbank, die Uhren der Instanzen müssen nicht übereinstimmen. Solange eine Verarbeitung lebt, weist jede Instanz einen weiteren Start ihres Uploads mit `409` ab. Fällt eine Instanz aus, sind ihre laufenden Verarbeitungen verloren: Drei Minuten nach dem letzten Heartbeat antwortet ihr Status mit `404`. Der Upload bleibt und lässt sich dann erneut starten.

Kann eine Instanz ihren Heartbeat nicht schreiben, bricht sie spätestens zweieinhalb Minuten nach dem letzten Erfolg alle ihre Verarbeitungen ab, bevor die anderen Instanzen sie für tot halten. Der Upload bleibt. Ist die Datenbank beim Abbruch wieder erreichbar, enden sie als `Cancelled`, sonst antwortet ihr Status drei Minuten nach dem letzten Heartbeat mit `404`. Ein Datenbankausfall von mehr als zweieinhalb Minuten bricht damit alle laufenden Verarbeitungen ab, auch wenn nur eine Instanz läuft. Die Regeln beschreibt [Lebendigkeit](./docs/Ausfuehrungsprotokoll.md#lebendigkeit).

## Löschen von Lieferungen

Ob Lieferanten ihre eigenen [Lieferungen](./GLOSSARY.md#lieferung) löschen dürfen, und die eines Maschinen-Clients, für den sie verantwortlich sind, steuert der Abschnitt `Delivery` (Standard: nein). Admins dürfen immer löschen, ohne Frist.

```json
"Delivery": {
    "UploaderDeleteEnabled": true,
    "DeleteDuration": "02:00:00", // bis zwei Stunden nach der Abgabe
    "DeleteRestrictInterval": "0 0 * * *" // höchstens bis zur nächsten Mitternacht
}
```

Das [Löschfenster](./GLOSSARY.md#löschfenster) schliesst zum früheren der beiden Zeitpunkte; ohne `DeleteDuration` und ohne `DeleteRestrictInterval` schliesst es nie. `DeleteRestrictInterval` ist ein Cron-Ausdruck mit fünf Feldern und gilt in der Zeitzone des Servers: Das Docker-Image setzt `TZ=Europe/Zurich`, unter Windows gilt die Zeitzone des Systems. Welche Zone gilt, steht beim Start im Log. Eine Dauer von null oder weniger und ein ungültiger Cron-Ausdruck verhindern den Start.

Der STAC-Katalog zeigt eine Lieferung erst, wenn ihr Löschfenster geschlossen ist, auch Admins, und erst dann lassen sich ihre Dateien herunterladen. Dürfen Lieferanten nicht löschen, ist das gleich nach der Abgabe der Fall; schliesst das Löschfenster nie, erscheint keine Lieferung. Massgebend ist die aktuelle Konfiguration: Wer das Löschfenster verlängert, nimmt bereits gezeigte Lieferungen wieder aus dem Katalog, bis das neue Fenster geschlossen ist.

Die Dateien einer Lieferung liegen in ihrem Lieferverzeichnis `<Storage:AssetsDirectory>/<jobId>`. geopilot löscht ein Lieferverzeichnis nur, wenn die Datenbank seine Lieferung als gelöscht führt. Passen Datenbank und Lieferverzeichnisse nicht zusammen, etwa nach dem Restore einer älteren Datenbank, schreibt jeder Lauf des Aufräumdienstes (alle `Processing:JobCleanupInterval`, der erste beim Start) eine Warnung mit der Zahl und den ersten Job-IDs: für Lieferverzeichnisse ohne Lieferung (die Datenbank ist älter als die Dateien) und für Lieferungen ohne Lieferverzeichnis (die Dateien sind älter als die Datenbank). geopilot löscht und ergänzt dabei nichts. Den Abgleich macht ein Betreiber von Hand; bis dahin bleibt die Warnung.

## Weitergabe von Lieferungen

Ist eine [Lieferung](./GLOSSARY.md#lieferung) abgeschlossen, kann geopilot sie weitergeben, etwa in eine [Ablage](./docs/pipeline/Kanaele/ablage.md) auf dem Server, aus der die Systeme des Empfängers sie übernehmen. Ist sie weitergegeben, kann geopilot darüber berichten, etwa mit einer [Info-Mail](./docs/pipeline/Kanaele/mail.md) an die Empfänger des Mandats, die mit einem Schalter auch an den Lieferanten geht. Was mit den Lieferungen eines Mandats geschieht, legt ein [Reaktions-Satz](./GLOSSARY.md#reaktions-satz) in der Pipeline-Definition fest (`channels` und `reaction_sets`, siehe [Reaktionen nach dem Abschluss](./docs/pipeline/Pipelines.md#reaktionen-nach-dem-abschluss)). In der Administration wählt ein Mandat einen Reaktions-Satz und füllt die Werte, die der Reaktions-Satz von ihm verlangt, etwa seinen Unterordner der Ablage oder die Empfänger der Info-Mail.

Die [Weitergabe](./GLOSSARY.md#weitergabe) beginnt, sobald das [Löschfenster](#löschen-von-lieferungen) geschlossen ist. Ein Mandat mit einem Reaktions-Satz verlangt deshalb ein [Löschfenster](./GLOSSARY.md#löschfenster), das schliesst, sonst startet geopilot nicht. Im STAC-Katalog erscheint eine solche Lieferung erst, wenn sie weitergegeben ist, auch für Admins.

Was ein [Kanal](./GLOSSARY.md#kanal) vom Betrieb braucht, steht in seiner Basis-Konfiguration unter `Pipeline:ChannelConfigs`, für die Ablage das Basisverzeichnis:

```json
"Pipeline": {
    "ChannelConfigs": {
        "Geopilot.Pipeline.Channels.FileDrop.FileDropChannel": {
            "baseDirectory": "/drop" // Wird nie angelegt und muss für geopilot beschreibbar sein
        }
    }
}
```

Der Mail-Kanal braucht dort Server, Port und Absender und, wo der Server es verlangt, die Anmeldung. Das Passwort gehört in eine Umgebungsvariable oder einen Vault. Lokal fängt Mailpit aus dem Docker Compose die Mails ab: Die Entwicklungskonfiguration sendet dorthin, und die Mails stehen unter http://localhost:8025.

Im Container gehört das Basisverzeichnis auf ein eigenes Volume, das für den Benutzer beschreibbar ist, unter dem geopilot läuft. Wiederholungen, Zeitlimit und Abfrageintervall stehen unter `Delivery:Reactions`. Wie sich der Stand ablesen und eine gescheiterte Weitergabe zurücksetzen lässt und was eine Installation unter IIS braucht, beschreibt [Reaktionen betreiben](./docs/Reaktionen.md).

[^1]: Je nach Identity Provider steht ein Claim erst mit einem Scope im Token.
