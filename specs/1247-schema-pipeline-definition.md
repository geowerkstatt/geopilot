# Schema für Pipeline-Definitionen mit jeder Version ausliefern (#1247)

## Umsetzung

**Datei.** Das JSON-Schema der Pipeline-Definition liegt eingecheckt unter `docs/pipeline/pipeline-definition.schema.json`. Damit hat jedes Tag und jeder Branch das Schema, das zu seinem Code passt, und die CI braucht keinen neuen Schritt. Kunden tragen die URL der Datei in ihren Editor ein. Der Pfad ist damit eine öffentliche Adresse und bleibt, wie er ist. geopilot selbst liest das Schema nicht und verhält sich wie bisher.

**Erzeugen.** Ein Test in `Geopilot.Pipeline.Test` erzeugt das Schema mit `JsonSchemaExporter` aus `PipelineProcessConfig`. Die Konfigurationsklassen sind öffentlich, deshalb braucht `Geopilot.Pipeline` keinen neuen Code. Der Exporter sieht die Klassen aber wie der JSON-Serializer von .NET, nicht wie YamlDotNet. Ein Modifier am `DefaultJsonTypeInfoResolver`, `JsonStringEnumConverter`, `UnmappedMemberHandling.Disallow` und `TransformSchemaNode` stellen ihn deshalb so ein, dass das Schema den Regeln folgt, nach denen `PipelineFactory` die Definition liest:

- Ein Schlüssel heisst wie der Alias in `YamlMember`, ohne Alias so, wie ihn `UnderscoredNamingConvention` bildet.
- Enums stehen mit ihrem Namen in C#, so wie die Definitionen sie schreiben (`Delivery`, `StatusMessage`).
- Objekte erlauben wie in geopilot keine weiteren Schlüssel (`additionalProperties: false`). Ausgenommen sind `Parameterization` und `InputConfig`, weil ihre Schlüssel vom Prozess abhängen. Ihre Werte sind frei.
- `LocalizedText` ist ein Objekt mit einem Text pro Sprache. Die Sprachen sind nicht eingeschränkt, wie in `LocalizedText` selbst.
- `required` in C# und `[Required]` machen einen Schlüssel zur Pflicht. `[MinLength]` wird zu `minItems` und `[RegularExpression]` zu `pattern`. Nullable in C# erlaubt `null`, ausser mit `[Required]`.
- `$schema` nennt draft-07, weil die Editoren und der Validator diese Version gut kennen.

Prüfungen über mehrere Stellen, etwa `[ValidStepInputReference]` oder `[NoDuplicates]`, kann ein Schema nicht ausdrücken. Sie prüft weiterhin nur geopilot, wenn es die Definition lädt.

**Bewusst strenger.** An drei Stellen lehnt das Schema ab, was geopilot annimmt:

- Ausgabeaktionen klein geschrieben oder als Zahl (`delivery`, `1`). YamlDotNet liest Enums ohne Rücksicht auf Gross- und Kleinschreibung und auch als Zahl.
- Texte als Zahl oder Wahrheitswert (`id: 123`, `expression: true`, `de: 2025`). YamlDotNet liest sie als Text, der Editor als Zahl oder Wahrheitswert.
- `message` als einfacher Text (`message: Hallo`). geopilot lädt die Definition, verwirft den Text aber still.

Das ist gewollt. Die Doku und die Beispiele zeigen diese Formen nicht, und der Editor meldet den Text, den geopilot sonst still verwirft. Keine Definition unter `TestData` verwendet eine dieser Formen.

**Aktuell halten.** Der Test vergleicht das erzeugte Schema mit der eingecheckten Datei. Zeilenenden zählen dabei nicht, weil Git sie je nach System umwandelt. Wenn die Datei abweicht, schreibt er sie neu und schlägt fehl. Lokal genügt also ein Testlauf, und die neue Datei kommt in den PR. In der CI schlägt der Test fehl, solange die eingecheckte Datei veraltet ist. Die Datei findet er über die `.slnx`, wie `UseSolutionRelativeContentRoot` in den Api-Tests.

**Treue.** Jede Definition, die geopilot annimmt, muss das Schema bestehen. Sonst meldet der Editor Fehler, die geopilot nicht kennt. Geprüft werden:

- die zwei mitgelieferten Definitionen aus `src/Geopilot.Api/PipelineDefinitions`, ohne Filter. Dass sie gültig sind, prüft schon `PipelineDefinitionValidationTest`. Findet der Test keine Datei, schlägt er fehl.
- alle Definitionen unter `TestData/Pipeline`, für die `ValidateDefinition` gültig meldet, mit dem Ressourcenverzeichnis wie in `PipelineDefinitionValidationTest`.

Den Validator liefert das Paket `NJsonSchema` (MIT), nur im Testprojekt. Die Definitionen werden dafür nach dem Core Schema von YAML 1.2 in JSON übersetzt, so wie die Editoren sie lesen. Das sind wenige Zeilen mit YamlDotNet, ohne weiteres Paket.

**Im Editor.** Der Editor holt das Schema über `https://raw.githubusercontent.com/geowerkstatt/geopilot/<Stand>/docs/pipeline/pipeline-definition.schema.json`. Der Stand passt zum Image der Umgebung:

| Image | Stand |
|---|---|
| `edge` | `main` |
| `release` | `release` |
| `vX.Y.Z` | Tag `vX.Y.Z` |
| `latest`, `vX` | Tag der Version, die das Image enthält |

`main` und `release` zeigen immer den heutigen Stand des Branches. Der kann neuer sein als das Image, das gerade läuft. Das Repo ist öffentlich, die URL braucht also keine Anmeldung.

**Doku.**

- `docs/pipeline/Pipelines.md` bekommt einen Abschnitt «Schema». Er sagt, welcher Stand zu welchem Image passt und wie man das Schema einbindet. In VS Code geht das mit der Erweiterung YAML, entweder mit der Zeile `# yaml-language-server: $schema=<URL>` am Anfang der Datei oder mit `yaml.schemas` für ein Dateimuster. In JetBrains ordnet man das Schema in den Einstellungen zu. Der Abschnitt sagt auch, was erst geopilot beim Laden prüft: Referenzen, Parameter der Prozesse und Bedingungen. Und er nennt die Formen, die das Schema bewusst ablehnt.
- Die zwei mitgelieferten Definitionen bekommen die Zeile `# yaml-language-server: $schema=` mit dem relativen Pfad zur Datei. Dieser Pfad gilt nur im Repo. Wer eine Definition als Vorlage kopiert, ersetzt ihn durch die URL. Das sagt der Abschnitt «Schema».
- CHANGELOG unter Added: geopilot liefert ein JSON-Schema der Pipeline-Definition. Ein Editor mit YAML-Unterstützung meldet damit unbekannte Schlüssel, falsche Typen und fehlende Pflichtangaben schon beim Schreiben. Siehe `docs/pipeline/Pipelines.md`.

## Code-Review

- `Geopilot.Pipeline.Test.csproj`, Paket `NJsonSchema`: Es kommt eine Abhängigkeit dazu. Sie bringt `Newtonsoft.Json` und `Namotion.Reflection` mit.
- `docs/pipeline/pipeline-definition.schema.json` und die Einstellungen des Exporters im Test, der die Datei erzeugt: Kunden bauen darauf auf. Ihr Editor meldet, was das Schema ablehnt, und ihre Einbindung verweist auf den Pfad.

## Prüfung

- Der Test zum Aktuellhalten findet keine Abweichung.
- Der Test zur Treue besteht für alle geprüften Definitionen.
- Tabellentest mit Definitionen, die das Schema ablehnt. Jeder Fall trifft ein anderes Schlüsselwort, und der Test prüft die Art des Fehlers. So fällt auf, wenn der Validator ein Schlüsselwort nicht kennt.
  - `dispaly_name` statt `display_name`: `additionalProperties`
  - `steps` als Text: `type`
  - `noStepId.yaml`: `required`
  - eine unbekannte Ausgabeaktion: `enum`
  - `emptyOutputActions.yaml`: `minItems`
  - eine Id einer Reaktion mit Grossbuchstaben: `pattern`
  - die bewusst strengeren Fälle `delivery`, `id: 123` und `message: Hallo`. `id: 123` zeigt zugleich, dass die Übersetzung nach JSON Zahlen als Zahlen liefert.
- Beliebige Schlüssel unter `default_config` und `input` nimmt das Schema an.
- Smoke-Test in VS Code mit der Erweiterung YAML:
  1. `basicPipeline_01.yaml` öffnen: keine Meldung.
  2. `display_name` in `dispaly_name` ändern und `steps` durch einen Text ersetzen: Der Editor unterstreicht beides.
  3. Unter einem Schritt einen neuen Schlüssel beginnen: Der Editor schlägt die Schlüssel eines Schritts vor.
  4. Die Definitionen der gehosteten Umgebungen der geowerkstatt mit dem neuen Schema öffnen: Wenn geopilot eine Definition lädt, meldet der Editor nichts.
- CI ist grün.
