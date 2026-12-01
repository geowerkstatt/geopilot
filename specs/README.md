# Specs

Für jedes Ticket liegt hier vor der Umsetzung eine Spec, die sagt, wie es umgesetzt wird. Die Spec wird in einem eigenen PR reviewt, damit manuelles Review dort landet, wo es etwas bringt. Dabei entscheidet sich auch, ob der Umsetzungs-PR ein manuelles Review braucht. PRs ohne Ticket, etwa von Dependabot, laufen wie bisher.

Das Issue sagt, welches Problem gelöst wird, die Spec, wie. Was im Issue steht, wiederholt die Spec nicht.

## Ablauf

1. Der Autor bringt das Issue auf den Stand, den das Review braucht (siehe *Issue*), und schreibt die Spec auf einem eigenen Branch. Ob allein mit KI oder zusammen mit einem Teammitglied, überlassen wir seiner Einschätzung; eine aufwändige Spec zu zweit zu schreiben, kann sich lohnen. Auf dem Issue setzt er die Labels, die er für die Umsetzung vorschlägt (siehe *Review der Umsetzung*). Der PR braucht keine Beschreibung: Was das Review braucht, steht im Issue und in der Spec.
2. Ein Teammitglied reviewt die Spec zusammen mit dem Issue, prüft die Liste unter *Code-Review* und passt die Labels an, wo es anders entscheidet. Versteht es das Problem aus dem Issue nicht, geht zuerst das Issue an den Autor zurück. Mit dem Merge ist das Ticket Ready.
3. Die Umsetzung zweigt von dem Branch ab, in den die Spec gemergt wurde, und geht von Issue, Parent-Issue und Spec aus, auch wenn eine KI umsetzt. Ihr PR verlinkt den Spec-PR und löscht die Spec; braucht ein Ticket mehrere PRs, löscht sie der letzte.
4. Der Umsetzungs-PR übernimmt die Labels `code review` und `UI review` vom Issue, damit dort sichtbar ist, was zu tun ist. Seine Beschreibung übernimmt den Abschnitt *Code-Review* der Spec, mit den Methoden und Dateien der Umsetzung. Autor und KI prüfen die Umsetzung gegen die Spec, etwa mit `geow:review-branch`. Der PR sagt, was mit den Befunden geschehen ist. Erst wenn dieses Review abgeschlossen ist, setzt der Autor das Label `author reviewed`. Danach übernimmt ein anderes Teammitglied:
   - Ohne weitere Labels approved es, ohne selbst zu reviewen.
   - Mit `code review` reviewt es die Stellen, die die Beschreibung unter *Code-Review* nennt.
   - Mit `UI review` probiert es die Änderung zusätzlich kurz im GUI aus.

Weicht die Umsetzung von der Spec ab, sagt der PR das. Trifft dabei ein Kriterium für `code review` zu, nennt der PR die Stelle unter *Code-Review* und bekommt das Label, auch wenn das Issue es nicht hat.

Gelöscht wird die Spec, damit `specs/` nur zeigt, was spezifiziert und noch nicht umgesetzt ist. Eine umgesetzte Spec bliebe sonst als veralteter Stand liegen, den Mensch und KI für aktuell halten. Über ihren PR und die Git-Geschichte bleibt sie auffindbar. Wird ein Ticket ohne Umsetzung geschlossen, wird seine Spec ebenfalls gelöscht.

Beiträge von ausserhalb des Teams laufen nicht über diesen Ablauf und werden immer reviewt.

## Issue

Zuoberst steht das Problem in wenigen einfachen Sätzen, von Hand geschrieben und ohne Kenntnis des Codes verständlich; bei einem Feature ist das die User Story. Darunter folgen Akzeptanzkriterien und Abgrenzung. Gehört das Issue zu einem grösseren Vorhaben, hängt es als Sub-Issue unter dessen Issue, das den Kontext liefert. Was vorher erledigt sein muss, steht als Beziehung «Blocked by» am Issue, nicht im Text.

Ändert ein Kommentar den Umfang, wird der Text des Issues nachgeführt, bevor die Spec ins Review geht. Bleibt vom ursprünglichen Problem nichts übrig, ersetzt ein neues Issue das alte.

## Review der Umsetzung

Zwei Labels auf dem Issue sagen, wie der Umsetzungs-PR geprüft wird. Sie lassen sich kombinieren.

`code review`, sobald eines zutrifft:

- Kunden konfigurieren es oder bauen darauf auf: Neues in der Pipeline-Definition, brechende Änderungen an API, PipelineCore oder Betreiberdoku, Migrationen, die bestehende Daten anfassen. Eine Migration, die nur Spalten oder Tabellen hinzufügt, zählt nicht dazu.
- Es bringt ein neues architektonisches Konzept.
- Es ist sicherheitsrelevant, etwa Authentifizierung, Autorisierung, anonym erreichbare Endpunkte oder Uploads.
- Es kommt eine Abhängigkeit dazu: ein Paket (NuGet oder npm, auch eines nur für die Entwicklung), ein Container-Image oder ein externer Dienst. Updates bestehender Abhängigkeiten zählen nicht.
- Es ändert CI/CD oder Infrastruktur.

Ohne `code review` bleiben additive, leicht umkehrbare Änderungen innerhalb bestehender Konzepte, zum Beispiel ein neues Attribut in einer API-Antwort, das das GUI anzeigt.

`UI review`, wenn die Umsetzung das GUI ändert.

Nicht jeder Fall ist eindeutig. Wer die Spec reviewt, entscheidet; war ein Fall unklar, schärfen wir diese Liste nach.

## Spec schreiben

Dateiname `specs/<Issue>-<kurzname>.md`, zum Beispiel `specs/1195-protokoll.md`.

Die Spec sagt, wie das Ticket umgesetzt wird und woran sich zeigt, dass es funktioniert. Problem, Akzeptanzkriterien, Abgrenzung und Abhängigkeiten stehen im Issue. Ausser dem eigenen nennt die Spec keine Issues und PRs; was die Umsetzung von dort braucht, sagt sie selbst. Entscheidet sie etwas, das den Umfang ändert, wird das Issue nachgeführt.

Die Spec bleibt kurz und enthält nur so viel, wie das Review braucht. Mehr als etwa 1000 Wörter lassen sich schlecht in einem Zug reviewen; braucht sie mehr, wird das Ticket geteilt. Abschnitte ohne Inhalt fallen weg, eine Spec ohne `code review` hat oft keine zehn Zeilen. Ausführliche Umsetzungspläne einer KI gehören nicht hierher.

Die Spec verwendet die Begriffe aus [`GLOSSARY.md`](../GLOSSARY.md), und die KI prüft sie beim Schreiben dagegen, etwa mit dem Skill `domain-modeling` aus [mattpocock/skills](https://github.com/mattpocock/skills). Führt die Spec einen Begriff ein oder ändert sie einen, erklärt sie ihn unter *Begriffe*, und der Umsetzungs-PR übernimmt ihn ins Glossar.

Mit `code review` nennt die Spec unter *Code-Review* jede Stelle, auf die ein Kriterium zutrifft, und welches, so genau, wie es vor der Umsetzung geht, etwa eine Klasse, einen Endpunkt oder eine Migration. Ohne eine solche Stelle braucht es kein `code review`.

Das Repo ist öffentlich. Für Specs gelten dieselben Regeln wie für Issues: keine Namen von Kunden oder Personen. Liegt ein Ticket nicht hier, etwa weil es eine Sicherheitslücke beschreibt, liegt seine Spec im selben Repo wie das Ticket.

```markdown
# <Titel des Issues> (#<Issue>)

## Begriffe

<Nur Begriffe, die neu sind oder sich ändern.>

## Umsetzung

<Entscheide: Ansatz, betroffene Stellen und Konfiguration, Reihenfolge innerhalb des Tickets.>

## Code-Review

<Nur mit `code review`: jede Stelle, auf die ein Kriterium zutrifft, und welches.>

## Prüfung

<Woran sich zeigt, dass es funktioniert: Tests und Smoke-Test zu den Akzeptanzkriterien des Issues.>
```
