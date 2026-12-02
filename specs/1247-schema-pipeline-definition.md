# Schreibhilfe im Editor für Pipeline-Definitionen (#1247)

## Umsetzung

**Datei.** Das JSON-Schema liegt eingecheckt unter `docs/pipeline/pipeline-definition.schema.json`. geopilot liest es nicht.

**Erzeugen.** Ein Test in `Geopilot.Pipeline.Test` erzeugt das Schema (draft-07) mit `JsonSchemaExporter` aus `PipelineProcessConfig`. Der Exporter sieht die Klassen wie der JSON-Serializer von .NET. Der Test stellt ihn so ein, dass das Schema der Definition folgt, wie `PipelineFactory` sie liest: Schlüssel wie in `YamlMember`, Enums mit ihrem Namen, `LocalizedText` als Objekt mit einem Text pro Sprache, Pflichtangaben, Mindestlängen und Muster aus den Attributen der Klassen. Unbekannte Schlüssel lehnt das Schema ab, ausser unter `Parameterization` und `InputConfig`.

Weicht das Ergebnis von der eingecheckten Datei ab, schreibt der Test sie neu und schlägt fehl. Ein lokaler Testlauf genügt, die neue Datei kommt in den PR.

**Schreibhilfe.**

- Jeder Schlüssel und jede Ausgabeaktion bekommt einen englischen Hover-Text. Die Texte stehen im Testprojekt in einer Tabelle, Schlüssel ist Typ und Member, etwa `StepConfig.ProcessId`. Fehlt ein Text, schlägt der Test fehl. Die Texte der Ausgabeaktionen stehen zusätzlich in `enumDescriptions`, das VS Code in der Vorschlagsliste zeigt.
- `implementation` schlägt unter `processes` die Prozesse von geopilot vor (Klassen mit einer Methode `[PipelineProcessRun]`) und unter `channels` die Kanäle von geopilot (Klassen, die `IDeliveryChannel` implementieren). Über `anyOf` bleibt jeder andere Text gültig, etwa eine Klasse aus einem Plugin.
- `LocalizedText` schlägt `de`, `fr`, `it` und `en` vor und lässt andere Sprachen zu.

**Strenger als geopilot.** An drei Stellen markiert der Editor, was geopilot annimmt: Ausgabeaktionen klein geschrieben oder als Zahl (`delivery`, `1`), Texte als Zahl oder Wahrheitswert (`id: 123`, `expression: true`) und `message` als einfacher Text, den geopilot still verwirft. Doku und Beispiele zeigen diese Formen nicht.

**Bedingung ohne `expression`.** Der Exporter übernimmt das C#-Schlüsselwort `required` als Pflichtangabe, der Editor markiert also eine Bedingung ohne `expression`. geopilot nimmt sie heute an: `ConditionConfig.Expression` hat als einziger Member der Definition `required` ohne `[Required]`, die Prüfung beim Start überspringt leere Ausdrücke, und erst der Lauf reicht den fehlenden Ausdruck an NCalc weiter. `Expression` bekommt deshalb `[Required(AllowEmptyStrings = false, ...)]` wie die anderen Member. Dann meldet geopilot die fehlende `expression` beim Start.

**Im Editor.** Die zwei mitgelieferten Definitionen verweisen in der ersten Zeile mit `# yaml-language-server: $schema=` auf die Datei. Definitionen in anderen Repos verweisen auf `https://raw.githubusercontent.com/geowerkstatt/geopilot/main/docs/pipeline/pipeline-definition.schema.json`. Das Repo ist öffentlich, die URL braucht keine Anmeldung.

**Doku.** `docs/pipeline/Pipelines.md` bekommt einen Abschnitt «Schreibhilfe im Editor»: wie man das Schema in VS Code mit der YAML-Erweiterung von Red Hat einbindet, was Visual Studio davon zeigt, welche Formen der Editor strenger markiert und dass alles Weitere geopilot beim Start prüft. Er erwähnt, dass in der URL statt `main` auch der Tag einer Version stehen kann.

## Prüfung

- Der Test findet keine Abweichung zur eingecheckten Datei. Ohne Hover-Text für einen Schlüssel schlägt er fehl.
- Ein Test zeigt, dass die Prüfung beim Start eine Bedingung ohne `expression` meldet.
- Smoke-Test in VS Code mit der YAML-Erweiterung, in einer neuen Definition mit Verweis auf das Schema:
  1. Ctrl+Space schlägt oben und in einem Schritt die passenden Schlüssel vor.
  2. Hover über `process_id` zeigt den englischen Text.
  3. Ctrl+Space nach `implementation:` zeigt die Prozesse von geopilot. Ein erfundener Klassenname bleibt unmarkiert.
  4. Ctrl+Space unter `display_name` zeigt `de`, `fr`, `it` und `en`.
  5. `dispaly_name`, `steps` als Text, ein Schritt ohne `process_id` und die Aktion `download` sind markiert.
- Die Definitionen der gehosteten Umgebungen der geowerkstatt mit dem Schema öffnen: Der Editor markiert höchstens die drei strengeren Formen. Eine Bedingung ohne `expression` würde nach der Änderung den Start verhindern und wird vorher ergänzt.
