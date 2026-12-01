# Schema für Pipeline-Definitionen mit jeder Version ausliefern (#1247)

## Umsetzung

**Datei.** Das JSON-Schema der Pipeline-Definition liegt eingecheckt unter `docs/pipeline/pipeline-definition.schema.json`. Damit hat jedes Tag und jeder Branch das Schema, das zu seinem Code passt, und die CI braucht keinen neuen Schritt. Kunden tragen die URL der Datei in ihren Editor ein. Der Pfad ist damit eine öffentliche Adresse und bleibt, wie er ist. geopilot selbst liest das Schema nicht.

**Erzeugen.** Ein Test in `Geopilot.Pipeline.Test` erzeugt das Schema (draft-07) mit `JsonSchemaExporter` aus `PipelineProcessConfig`. Der Exporter sieht die Klassen wie der JSON-Serializer von .NET, nicht wie YamlDotNet. Der Test stellt ihn deshalb so ein, dass das Schema den Regeln folgt, nach denen `PipelineFactory` die Definition liest: Schlüssel wie in `YamlMember`, Enums mit ihrem Namen, `LocalizedText` als Objekt mit einem Text pro Sprache, Pflichtangaben, Mindestlängen und Muster aus `required` und den Attributen der Klassen. Unbekannte Schlüssel lehnt das Schema ab wie geopilot, ausser unter `Parameterization` und `InputConfig`, deren Schlüssel vom Prozess abhängen.

Weicht das erzeugte Schema von der eingecheckten Datei ab, schreibt der Test sie neu und schlägt fehl. Lokal genügt also ein Testlauf, und die neue Datei kommt in den PR.

**Bewusst strenger.** An drei Stellen lehnt das Schema ab, was geopilot annimmt:

- Ausgabeaktionen klein geschrieben oder als Zahl (`delivery`, `1`).
- Texte als Zahl oder Wahrheitswert (`id: 123`, `expression: true`). YamlDotNet liest sie als Text, der Editor nicht.
- `message` als einfacher Text (`message: Hallo`). geopilot verwirft den Text still.

Die Doku und die Beispiele zeigen diese Formen nicht, und keine Definition unter `TestData` verwendet sie.

**Treue.** Jede Definition, die geopilot annimmt, muss das Schema bestehen. Sonst meldet der Editor Fehler, die geopilot nicht kennt. Ein Test prüft das für die zwei mitgelieferten Definitionen und für alle unter `TestData/Pipeline`, die `ValidateDefinition` gültig meldet. Den Validator liefert das Paket `NJsonSchema`, nur im Testprojekt. Die Definitionen übersetzt der Test nach dem Core Schema von YAML 1.2 in JSON, so wie die Editoren sie lesen.

**Im Editor.** Der Editor holt das Schema über `https://raw.githubusercontent.com/geowerkstatt/geopilot/<Stand>/docs/pipeline/pipeline-definition.schema.json`. Das Repo ist öffentlich, die URL braucht keine Anmeldung. Der Stand passt zum Image der Umgebung:

| Image | Stand |
|---|---|
| `edge` | `main` |
| `release` | `release` |
| `vX.Y.Z` | Tag `vX.Y.Z` |
| `latest`, `vX` | Tag der Version, die das Image enthält |

`main` und `release` können neuer sein als das Image, das gerade läuft.

**Doku.** `docs/pipeline/Pipelines.md` bekommt einen Abschnitt «Schema»: wie man es in VS Code und JetBrains einbindet, welcher Stand zu welchem Image passt, was erst geopilot beim Laden prüft und welche Formen das Schema bewusst ablehnt. Die zwei mitgelieferten Definitionen verweisen mit `# yaml-language-server: $schema=` auf die Datei im Repo. Wer eine davon als Vorlage kopiert, ersetzt den Pfad durch die URL.

## Code-Review

- `Geopilot.Pipeline.Test.csproj`, Paket `NJsonSchema`: Es kommt eine Abhängigkeit dazu. Sie bringt `Newtonsoft.Json` und `Namotion.Reflection` mit.
- `docs/pipeline/pipeline-definition.schema.json` und die Einstellungen des Exporters im Test, der die Datei erzeugt: Kunden bauen darauf auf. Ihr Editor meldet, was das Schema ablehnt, und ihre Einbindung verweist auf den Pfad.

## Prüfung

- Der Test zum Aktuellhalten findet keine Abweichung, der Test zur Treue besteht.
- Ein Tabellentest lehnt je eine Definition pro Schlüsselwort ab (`additionalProperties`, `type`, `required`, `enum`, `minItems`, `pattern`) und prüft die Art des Fehlers. So fällt auf, wenn der Validator ein Schlüsselwort nicht kennt. Dazu kommen die bewusst strengeren Fälle. `id: 123` zeigt zugleich, dass die Übersetzung nach JSON Zahlen als Zahlen liefert.
- Beliebige Schlüssel unter `default_config` und `input` nimmt das Schema an.
- Smoke-Test in VS Code mit der Erweiterung YAML:
  1. In `basicPipeline_01.yaml` `display_name` in `dispaly_name` ändern und `steps` durch einen Text ersetzen: Der Editor unterstreicht beides.
  2. Die Definitionen der gehosteten Umgebungen der geowerkstatt mit dem neuen Schema öffnen: Wenn geopilot eine Definition lädt, meldet der Editor nichts.
