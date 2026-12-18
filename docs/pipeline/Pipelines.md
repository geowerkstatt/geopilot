# Dokumentation und Konzepte im Zusammenhang mit geopilot und Pipelines

## Was ist eine Pipeline bei geopilot?

Eine [Pipeline](../../GLOSSARY.md#pipeline) in geopilot ist eine Abfolge von Verarbeitungsschritten, die auf hochgeladene Daten angewendet werden, um ein bestimmtes Ergebnis zu erzielen.
Diese Schritte können verschiedene Operationen umfassen, wie z.B. Validierung, Transformation, Analyse oder Visualisierung.
Pipelines ermöglichen es, komplexe Datenverarbeitungsprozesse zu automatisieren und effizient zu gestalten.
Dabei können verschiedene Inputs und Outputs der Schritte miteinander verbunden werden, um die gewünschten Ergebnisse zu erzielen.

Die von der Pipeline verarbeiteten Daten können im Anschluss für die Datenlieferung verwendet werden.

## Wie ist eine Pipeline aufgebaut?

Alle [Pipelines](../../GLOSSARY.md#pipeline) stehen in einer gemeinsamen Pipeline-Definition, einer YAML-Datei; pro Umgebung gibt es genau eine. Eine Pipeline ihrerseits enthält einen oder mehrere Schritte und beschreibt deren Konfigurationen und Logik. Der Aufbau einer Pipeline-Definition ist folgendermassen strukturiert:

- __Prozesse__: Eine Liste von möglichen Prozessen (processes), die in den Schritten (steps) verwendet werden können. Jeder Prozess hat eine eindeutige Identifikation (ID), über die er in den Schritten referenziert werden kann. Ein Prozess kann dabei in mehreren Schritten verwendet werden. Ein Prozess kann eine Standardkonfiguration haben, welche in den Schritten überschrieben werden kann. Jeder Prozess muss die Klasse, welche die Logik des Prozesses enthält, definieren.
- __Pipelines__: Eine Liste von Pipelines, welche die Verarbeitungsschritte beschreibt, die sequenziell ausgeführt werden. Jede Pipeline hat eine eindeutige Identifikation (ID) und eine Liste von Schritten.
  - __Starteingaben__: Optional. Was die Pipeline beim Start einer Verarbeitung verlangt und weder aus dem Upload noch aus der Definition kommt, etwa eine Datei einer früheren Lieferung, siehe [Starteingaben](#starteingaben).
  - __Schritte__: Eine Liste von Schritten, die in der Pipeline ausgeführt werden. Jeder Schritt hat eine innerhalb der Pipeline eindeutige Identifikation (ID). Des Weiteren definiert der Schritt, wie er an seine Daten kommt und wie er seine Ergebnisse zur Verfügung stellt. Eine Referenz auf einen Prozess definiert die Logik des Schrittes, welche ausgeführt wird. Die Konfiguration des Schrittes überschreibt die Standardkonfiguration des Prozesses, und definiert somit die spezifische Logik des Schrittes.

## Wer darf eine Pipeline ausführen?

Die Berechtigung zur Ausführung einer [Pipeline](../../GLOSSARY.md#pipeline) wird über die Mandate geregelt. Ein Mandat wird über Organisationen Benutzern zugeordnet und kann zusätzlich öffentlich sein. Ein öffentliches Mandat kann jede Person prüfen, auch ohne Anmeldung. Liefern können nur angemeldete Mitglieder der zugeordneten Organisationen.

## Wie ist der Ablauf einer Pipeline-Ausführung?

Zu Beginn wählt der Anwender ein Mandat aus welches per ID auf eine [Pipeline](../../GLOSSARY.md#pipeline) referenziert. Anhand dieser Referenz wird die Pipeline-Definition geladen. Jede Ausführung besitzt dabei seine eigene Pipeline-Instanz, welche die Informationen über die Ausführung der Pipeline enthält, wie z.B. die aktuellen Schritte und Prozessoren. Die Schritte innerhalb der Pipeline werden sequenziell ausgeführt, d.h. es wird erst mit dem nächsten Schritt begonnen, wenn der vorherige Schritt abgeschlossen ist.

### Status der Pipeline und Schritte

Schlägt ein Schritt fehl, so schlägt die gesamte Pipeline-Ausführung fehl und die darauffolgenden Schritte werden nicht ausgeführt. 

#### Schritte

Die Schritte können dabei verschiedene Stati durchlaufen, welche den aktuellen Stand der Schritt-Ausführung beschreiben. Diese Stati sind:

- `Pending`: Schritt wurde noch nicht gestartet, und befindet sich in der Warteschlange.
- `Skipped`: Schritt wurde aufgrund einer Condition übersprungen und nicht ausgeführt ([Bedingungen](#conditions-auf-schritten)).
- `Running`: Schritt ist aktuell in Bearbeitung.
- `Success`: Schritt wurde erfolgreich abgeschlossen.
- `Warning`: Schritt wurde ausgeführt, hat aber Probleme gemeldet (eine `warn_conditions`-POST-Condition traf zu). Die Pipeline läuft normal weiter; der Schritt gilt nicht als Fehler.
- `DeliveryRestriction`: Schritt wurde ausgeführt, schränkt aber die Datenlieferung ein (eine `restrict_delivery_conditions`-POST-Condition traf zu). Die Pipeline läuft normal weiter und der Schritt gilt nicht als Fehler, die produzierten Daten dürfen aber nicht geliefert werden.
- `Error`: Schritt ist durch eigene Verarbeitungslogik fehlgeschlagen.
- `Cancelled`: Schritt wurde vor Abschluss von aussen abgebrochen (z.B. Zeitüberschreitung der [Verarbeitung](../../GLOSSARY.md#verarbeitung) oder Shutdown des Hosts). Wird bewusst von `Error` unterschieden, weil der Schritt nicht aufgrund eines Verarbeitungsfehlers, sondern durch eine externe Unterbrechung beendet wurde.

#### Pipeline

Der Status der Pipeline ergibt sich aus den Stati der Schritte.

- `Pending`: Alle Schritte befinden sich im Status `Pending`.
- `Running`: Ein Schritt befindet sich im Status `Running`, und es gibt keinen Schritt im Status `Error`.
- `Success`: Alle Schritte haben mit dem Status `Success` oder `Skipped` abgeschlossen.
- `Warning`: Alle Schritte haben terminal abgeschlossen, mindestens einer im Status `Warning` und die übrigen `Success` oder `Skipped` (kein `Error`, kein `Cancelled`, kein `DeliveryRestriction`). Ein `Warning`-Status verhindert die Datenlieferung nicht von sich aus.
- `DeliveryRestriction`: Alle Schritte haben terminal abgeschlossen, mindestens einer im Status `DeliveryRestriction` und die übrigen `Success`, `Skipped` oder `Warning` (kein `Error`, kein `Cancelled`). Die Datenlieferung ist nicht möglich. Dieser Status hat Vorrang vor `Warning`.
- `Failed`: Ein Schritt hat mit dem Status `Error` abgeschlossen (die darauffolgenden Schritte wurden nicht mehr ausgeführt).
- `Cancelled`: Mindestens ein Schritt befindet sich im Status `Cancelled` und kein Schritt ist im Status `Error`. Tritt auf, wenn die Pipeline während der Ausführung von aussen abgebrochen wurde (z.B. Zeitüberschreitung der Verarbeitung oder Shutdown des Hosts). Eine `Cancelled`-Pipeline verhindert die Datenlieferung.

### Datenfluss in der Pipeline

Ein Schritt und somit auch ein Prozess kann 1-n Inputs und 1-n Outputs haben. Die Inputs eines Schrittes werden von vorherigen Schritten bezogen. Ein Input kann zudem die hochgeladenen Dateien über `${upload()}` beziehen. Ebenso kann ein Input über eine Datei-Referenz `${file(pfad)}` eine Datei aus dem konfigurierten Ressourcen-Verzeichnis beziehen. Über `${start_input(id)}` bezieht ein Input eine [Starteingabe](#starteingaben). Die Outputs eines Schrittes sind implizit alle öffentlichen, lesbaren Properties seines Prozess-Ergebnisses; sie stehen den darauffolgenden Schritten unter ihrem Property-Namen (PascalCase) zur Verfügung, ohne einzeln deklariert werden zu müssen.

Die Daten der Schritte werden in einem Pipeline-Context akkumuliert. Die Schritte beziehen ihren Input von diesem Pipeline-Context. Downloads und Visualisierungen stehen bereit, sobald der jeweilige Schritt abgeschlossen ist. Die Dateien für die Datenlieferung werden erst am Ende der Pipeline-Ausführung bereitgestellt, und nur wenn die [Lieferung](../../GLOSSARY.md#lieferung) möglich ist. Welche Behandlung eine Ausgabe erhält, wird über `output_actions` gesteuert: dort wird einer Result-Property über ihren Namen eine oder mehrere Actions zugewiesen. Die folgenden Actions können definiert werden:

- `Download`: Die Daten werden zum Download bereitgestellt, und können von den Anwendern heruntergeladen werden. Der Wert muss ein `IPipelineFile` oder eine Sammlung davon (`IEnumerable<IPipelineFile>`) sein. Der deklarierte Typ der Property wird beim Laden geprüft: Eine Property, die gar keine Datei liefern kann, verhindert den Start. Ist der Wert zur Laufzeit nicht gesetzt (`null`), schlägt der Schritt fehl.
- `Delivery`: Die Daten werden in der Lieferung mit abgegeben. Der Wert muss ein `IPipelineFile` oder eine Sammlung davon (`IEnumerable<IPipelineFile>`) sein; auch hier wird der deklarierte Typ beim Laden geprüft. Ist der Wert zur Laufzeit nicht gesetzt (`null`), wird nichts geliefert, und der Schritt schlägt anders als bei `Download` nicht fehl. Die Lieferung enthält nur **genau** die Dateien, die von einem Schritt als `Delivery` getaggt wurden. Um hochgeladene Dateien in der Lieferung zu berücksichtigen, wird üblicherweise ein Matcher-Schritt verwendet, der die Uploads als `${upload()}` erhält und seine Treffer und optional seine `UnmatchedFiles` als `Delivery` taggt. Der Asset-Typ einer gelieferten Datei ergibt sich aus ihrer Herkunft: kam sie als Upload in die Pipeline, wird sie als `PrimaryData` geführt, wurde sie innerhalb der Pipeline erzeugt oder bearbeitet, als `ProcessedData`. Enthält eine Lieferung keine einzige `Delivery`-getaggte Datei, wird die Lieferung mit einem Fehler abgelehnt.
- `StatusMessage`: Kann für die Bereitstellung von Statusnachrichten verwendet werden, welche in der Benutzeroberfläche angezeigt werden. Der Typ für Daten welche als StatusMessage bereitgestellt werden, ist `LocalizedText` (ab PipelineCore 1.3). Aus Gründen der Abwärtskompatibilität wird weiterhin auch ein `Dictionary<string, string>` akzeptiert. Key ist dabei der Sprachcode (z.B. `de`, `en`, `fr`, `it`), und Value die Nachricht in der entsprechenden Sprache.
- `Visualization`: Markiert die Ausgabe als Visualisierung. Der zugewiesene Wert muss ein `IVisualization`-Envelope sein (keine Datei); wie bei `Download` wird der deklarierte Typ beim Laden geprüft, und ein zur Laufzeit nicht gesetzter Wert (`null`) lässt den Schritt fehlschlagen. Die Runtime serialisiert ihn zu JSON (camelCase, `null`-Felder werden weggelassen), legt ihn im dedizierten Visualisierungs-Store ab und vermerkt eine Referenz auf dem Schritt, ausgeliefert wird er über den Visualisierungs-Endpunkt. Das JSON ist ein selbstbeschreibender Envelope `{ "type": <Diskriminator>, "data": <Payload> }`: `type` wählt die Frontend-Komponente, `data` ist der von ihr gerenderte Payload. Das konkrete `data`-Format ist prozessor-spezifisch und bei der jeweiligen Prozessor-Doku beschrieben. Diese Ausgabeaktion ist **eingebauten Prozessoren vorbehalten**: `IVisualization` ist nicht Teil des Plugin-Vertrags, und die darstellende Komponente liegt im geopilot-Frontend (siehe [Plugin-System](pluginSystem.md)).

Der Zugriff auf diese Daten erfolgt über eine Referenz in der Form `${step_output(stepId.PropertyName)}`: `stepId` wählt den vorherigen Schritt, von welchem die Daten bezogen werden, und `PropertyName` ist der Name der Result-Property (PascalCase) des Prozesses dieses Schrittes.

Die Daten können dabei verschiedene Typen haben. Dies können einfache Datentypen wie Strings oder Zahlen sein, aber auch komplexe Datentypen wie Dateien (z.B. `IPipelineFile`) oder Listen. Es ist dabei zu beachten, dass die Daten, welche von einem Schritt bereitgestellt werden, von den darauffolgenden Schritten verarbeitet werden können. Um dies zu gewährleisten muss die Dokumentation des jeweilig verwendeten Prozessors konsultiert werden. Dabei muss sowohl der Typ, als auch der Namen, unter welchem die Daten dem Prozessor bereitgestellt werden, übereinstimmen. Stimmt dies nicht überein, startet die Applikation nicht (siehe [Validierungen](#validierungen)).

Es ist möglich, dass die Daten von einem Schritt von mehreren darauffolgenden Schritten verarbeitet werden können. Ebenso ist es möglich, dass sich mehrere Schritte auf den gleichen Datensatz beziehen. Durch diese Möglichkeiten lassen sich Ausführungsstränge öffnen und wieder zusammenführen.

Das folgende Beispiel zeigt diese Verknüpfungen an einer Pipeline mit drei Schritten. Der Output `Dateien` des Schrittes `zuordnung` wird von zwei Schritten verwendet, und `paket` führt ihn mit dem `Protokoll` aus `pruefung` und einer Ressourcen-Datei in seinem Parameter `dateien` zusammen. Schritt-IDs, Parameter und Property-Namen sind frei gewählt; welche Inputs und Outputs ein Prozessor hat, steht in seiner Dokumentation.

```mermaid
flowchart TB
    hochgeladen[/"Hochgeladene Dateien"/]
    literal("Literal in der Definition")
    ressourcen[/"Ressourcen-Verzeichnis"/]

    ctx_upload[("Pipeline-Context<br/>Upload")]
    ctx_zuordnung[("Pipeline-Context<br/>+ zuordnung: Dateien")]
    ctx_pruefung[("Pipeline-Context<br/>+ pruefung: Protokoll, Meldung, Karte")]
    ctx_paket[("Pipeline-Context<br/>+ paket: Paket")]

    zuordnung["Schritt zuordnung"]
    pruefung["Schritt pruefung"]
    paket["Schritt paket"]

    download{{"Download<br/>nach dem Schritt herunterladbar"}}
    visualisierung{{"Visualization<br/>nach dem Schritt zur Anzeige bereit"}}
    statusmeldung{{"StatusMessage<br/>als Statusnachricht des Schrittes angezeigt"}}
    lieferung{{"Delivery<br/>nach dem letzten Schritt in die Lieferung,<br/>sofern die Lieferung möglich ist"}}

    hochgeladen ==> ctx_upload
    ctx_upload -- "dateien: ${upload()}" --> zuordnung
    zuordnung ==> ctx_zuordnung
    ctx_zuordnung -- "datei: ${step_output(zuordnung.Dateien)}" --> pruefung
    literal -- "umfang: 449" --> pruefung
    pruefung ==> ctx_pruefung
    ctx_zuordnung -- "dateien: ${step_output(zuordnung.Dateien)}" --> paket
    ctx_pruefung -- "dateien: ${step_output(pruefung.Protokoll)}" --> paket
    ressourcen -- "dateien: ${file(vorlagen/liesmich.txt)}" --> paket
    paket ==> ctx_paket

    pruefung -. "Protokoll" .-> download
    pruefung -. "Karte" .-> visualisierung
    pruefung -. "Meldung" .-> statusmeldung
    paket -. "Paket" .-> lieferung
```

Legende:

- Parallelogramm: Datenquelle ausserhalb der Definition (Upload, Ressourcen-Verzeichnis)
- Abgerundetes Rechteck: Literal, direkt in der Definition geschrieben
- Rechteck: Schritt
- Zylinder: Pipeline-Context nach einem Schritt
- Sechseck: Output-Action
- Dicker Pfeil: legt Daten im Pipeline-Context ab
- Durchgezogener Pfeil: Input, beschriftet mit `parameter: quelle`
- Gestrichelter Pfeil: weist einer Property über `output_actions` eine Action zu

## Wie ist eine Pipeline-Definition aufgebaut?

```yaml
processes:
  - id: xtf_matcher
    implementation: Geopilot.Pipeline.Processes.Matcher.XtfMatcher.XtfMatcherProcess
    default_config:
      fileExtensions:
        - xtf
  - id: xtf_validator
    implementation: Geopilot.Pipeline.Processes.XtfValidation.XtfValidatorProcess
    default_config:
      validationProfile: DEFAULT
pipelines:
  - id: xtf_validation
    display_name:
      en: XTF Validation
      de: XTF Validierung
      fr: Validation XTF
      it: Validazione XTF
    steps:
      - id: xtf_matching
        display_name:
          en: XTF matching
          de: XTF Zuordnung
          fr: Correspondance XTF
          it: Corrispondenza XTF
        process_id: xtf_matcher
        input:
          files: "${upload()}"
      - id: validation
        display_name:
          en: XTF validation
          de: XTF Validierung
          fr: Validation XTF
          it: Validazione XTF
        process_id: xtf_validator
        process_config_overwrites:
          validationProfile: PROFILE-A
        input:
          transferFile: "${step_output(xtf_matching.XtfFiles)}"
        output_actions:
          - property: ErrorLog
            actions:
              - Download
          - property: XtfLog
            actions:
              - Download
```

- `processes`: Liste von Prozessen, welche in den Schritten verwendet werden können.
  - `processes[X].id`: Die eindeutige ID des Prozesses, welche in den Schritten referenziert werden kann.
  - `processes[X].implementation`: Die Implementierung für den aktuellen Prozess.
  - `processes[X].default_config`: Optionale Standard-Konfiguration für den aktuellen Prozess. Die Konfigurationsmöglichkeiten eines spezifischen Prozesses müssen in der Dokumentation des Prozesses nachgeschlagen werden. Diese Konfiguration kann in den Schritten überschrieben werden, um spezifisches Verhalten zu definieren. In diesem konkreten Beispiel definiert die Standard-Konfiguration des XTF Validators (`processes[1]`) das Profil `DEFAULT` und ein Poll-Intervall von 1000ms. Beim XTF Matcher (`processes[0]`) wird die Dateiendung `xtf` als Filter konfiguriert.
- `pipelines`: Liste von [Pipelines](../../GLOSSARY.md#pipeline), welche die Verarbeitungsschritte beschreiben.
  - `pipelines[0].id`: Eindeutige ID der Pipeline, welche zur Ausführung der Pipeline verwendet wird. Diese ID wird als Referenz im Mandat verwendet, um die Berechtigung zur Ausführung der Pipeline zu regeln.
  - `pipelines[0].display_name`: Anzeigename der Pipeline, der in der Benutzeroberfläche verwendet wird. Wir übersetzen üblicherweise die folgenden Sprachen: Deutsch 'de', Englisch 'en', Französisch 'fr' und Italienisch 'it'.
  - `pipelines[0].start_inputs`: Optional. Die [Starteingaben](#starteingaben) der Pipeline. Dieses Beispiel hat keine.
  - `pipelines[0].steps`: Liste der Schritte, die in der Pipeline ausgeführt werden. In diesem Beispiel ist der erste Schritt (`steps[0]`) der XTF Matcher, welcher die hochgeladenen Dateien filtert, und der zweite Schritt (`steps[1]`) die XTF Validierung.
    - `pipelines[0].steps[X].id`: ID des Schrittes. Diese ID muss für jeden Schritt innerhalb einer Pipeline eindeutig sein. In diesem Beispiel ist die ID des Matcher-Schrittes `xtf_matching` und die ID des Validierungsschrittes `validation`.
    - `pipelines[0].steps[X].display_name`: Anzeigename des Schrittes, der in der Benutzeroberfläche verwendet wird. Wir übersetzen üblicherweise die folgenden Sprachen: Deutsch 'de', Englisch 'en', Französisch 'fr' und Italienisch 'it'.
    - `pipelines[0].steps[X].process_id`: Referenz auf die ID des Prozesses, welche die Logik des Schrittes definiert. In diesem Beispiel wird im Validierungsschritt (`steps[1]`) der Prozess `xtf_validator` verwendet, welcher in der Liste der Prozesse definiert ist (siehe `processes[1].id`).
    - `pipelines[0].steps[X].process_config_overwrites`: Überschreibt die Standard-Konfiguration des Prozesses, um spezifisches Verhalten für diesen Schritt zu definieren. In diesem Beispiel wird im Validierungsschritt (`steps[1]`) das `validationProfile` auf 'PROFILE-A' geändert.
    - `pipelines[0].steps[X].input`: Definiert, wie der Schritt an seine Eingabedaten kommt. Der Input ist eine Zuordnung (Map) von Prozessparameter-Namen zu Werten: Der Schlüssel ist der Name des Run-Methoden-Parameters, dem der Wert übergeben wird, der Wert ist die Quelle für diesen Parameter. Es können mehrere Parameter definiert werden, welche alle in der Dokumentation des verwendeten Prozessors beschrieben sein müssen. In diesem Beispiel wird im Validierungsschritt (`steps[1]`) der Parameter `transferFile` gesetzt, welcher den Output `XtfFiles` des Schrittes `xtf_matching` bezieht.
      - Schlüssel (im Beispiel `transferFile`): der Name des Prozessparameters, dem der Wert übergeben wird. Dieser Name muss der Dokumentation des verwendeten Prozesses entnommen werden und einen Parameter der Run-Methode treffen, sonst schlägt die Validierung beim Laden fehl.
      - Wert: entweder ein Literal (ein direkt geschriebener Wert wie `PROFILE-A`), oder eine Referenz auf den Output eines vorherigen Schrittes in der Form `${step_output(stepId.PropertyName)}`. Dabei ist `stepId` die ID eines Schrittes, welcher sich in der gleichen Pipeline vor dem aktuellen Schritt befindet, und `PropertyName` der Name der Result-Property (PascalCase) dieses Schrittes. Damit der Prozess den Wert korrekt verarbeiten kann, müssen Name und Typ übereinstimmen.
      - Mehrere Quellen auf denselben Parameter: Als Wert kann eine YAML-Liste von Einträgen (Referenzen und/oder Literale) angegeben werden, welche zu einem einzigen Parameter zusammengeführt werden. Bei einem Listen-Parameter (Array bzw. `params`) trägt jede Quelle ihre Werte bei. Bei einem **einwertigen** Parameter werden die Quellen genauso zusammengeführt, es muss danach aber genau ein Wert übrig bleiben: Quellen, die nichts liefern (eine leere Liste, ein `null` oder ein übersprungener Schritt), zählen nicht mit, und bleiben zwei oder mehr Werte übrig, schlägt der Schritt fehl. Das gilt auch für mehr als zwei Quellen; die Definition muss dann aber selbst dafür sorgen, dass höchstens eine davon einen Wert liefert, denn geprüft wird das erst zur Laufzeit. Damit lässt sich "die Datei kommt aus der einen **oder** der anderen Quelle" ausdrücken, ohne den Parameter auf eine Liste umzustellen.
      - Referenz auf einen übersprungenen Schritt: Ein übersprungener Schritt (siehe [PRE-Condition](#pre-condition)) führt keinen Prozess aus und liefert deshalb keinen Wert. Eine Referenz darauf ist trotzdem erlaubt und steuert einfach nichts bei: In einer Liste von Quellen entfällt der Eintrag, bei einem Listen-Parameter als einzige Quelle bleibt der Parameter leer, und bei einem einzelnen Parameter wird `null` übergeben, sofern der Parameter das zulässt. Damit lässt sich ein optionaler Zwischenschritt abbilden, ohne die nachfolgenden Schritte zu verdoppeln: Ein Entpack-Schritt wird übersprungen, wenn kein Archiv geliefert wurde, und der nachfolgende Schritt bezieht seine Dateien aus dem Upload **und** aus dem entpackten Archiv. Lässt ein einzelner Parameter kein `null` zu, schlägt der Schritt weiterhin fehl, mit einer Meldung, die den übersprungenen Schritt benennt.
      - Datei-Referenz: Als Wert kann eine Datei aus dem konfigurierten Ressourcen-Verzeichnis in der Form `${file(pfad)}` referenziert werden. Der Pfad ist relativ zum Ressourcen-Verzeichnis (Appsettings `Storage:ResourcesDirectory`), muss innerhalb dieses Verzeichnisses liegen (kein absoluter Pfad, keine `..`-Segmente) und wird dem Prozessparameter als `IPipelineFile` übergeben. Damit lässt sich eine konstante Datei (z.B. eine Vorlage oder eine Nachschlagetabelle) direkt injizieren, ohne dass ein vorheriger Schritt sie bereitstellen muss. Das Ressourcen-Verzeichnis wird vom Deployment bereitgestellt (z.B. als Volume gemountet).
      - Starteingabe: `${start_input(id)}` nennt eine [Starteingabe](#starteingaben) derselben Pipeline. Mit Antwort ist der Wert, den ihr Typ festlegt, bei `previous_delivery_asset_select` die gewählte Datei. Ohne Antwort steuert sie nichts bei, wie ein übersprungener Schritt.
    - `pipelines[0].steps[X].output_actions`: Optional. Weist einzelnen Result-Properties des Prozesses eine oder mehrere Actions zu. Die Outputs selbst müssen nicht deklariert werden: alle öffentlichen Properties des Prozess-Ergebnisses stehen den nachfolgenden Schritten implizit unter ihrem Property-Namen zur Verfügung. `output_actions` wird nur benötigt, wenn eine Property zusätzlich behandelt werden soll (herunterladbar, in der [Lieferung](../../GLOSSARY.md#lieferung), als Statusnachricht oder als Visualisierung). In diesem Beispiel werden vom Validierungsschritt (`steps[1]`) die Properties `ErrorLog` und `XtfLog` je zum Download bereitgestellt.
      - `pipelines[0].steps[X].output_actions[X].property`: Der Name der Result-Property des Prozesses (PascalCase), auf welche die Actions angewendet werden.
      - `pipelines[0].steps[X].output_actions[X].actions`: Die Liste der Actions für diese Property. Es kann eine oder mehrere Actions geben (z.B. `Download` und `Delivery` gemeinsam). Die Lieferung beinhaltet nur Dateien, welche explizit von einem Schritt als `Delivery`-Action bereitgestellt werden (siehe `Delivery` im [Datenfluss in der Pipeline](#datenfluss-in-der-pipeline)).
- `channels`: Optional. Liste von [Kanälen](../../GLOSSARY.md#kanal), welche in den [Reaktionen](../../GLOSSARY.md#reaktion) unter `reaction_sets` verwendet werden können, siehe [Reaktionen nach dem Abschluss](#reaktionen-nach-dem-abschluss).
- `reaction_sets`: Optional. [Reaktions-Sätze](../../GLOSSARY.md#reaktions-satz), die laufen, sobald eine Lieferung nicht mehr zurückgezogen werden kann, siehe [Reaktionen nach dem Abschluss](#reaktionen-nach-dem-abschluss).

## Starteingaben

Eine [Starteingabe](../../GLOSSARY.md#starteingabe) steht beim Start einer [Verarbeitung](../../GLOSSARY.md#verarbeitung) fest, kommt aber weder aus dem Upload noch aus der Definition. Die Pipeline deklariert sie unter `start_inputs`, und ein Schritt liest sie mit `${start_input(id)}` als Input. Das folgende Beispiel vergleicht den Upload mit einer Datei einer früheren [Lieferung](../../GLOSSARY.md#lieferung). Ohne gewählte Datei überspringt es den Vergleich.

```yaml
processes:
  - id: xtf_matcher
    implementation: Geopilot.Pipeline.Processes.Matcher.XtfMatcher.XtfMatcherProcess
    default_config:
      fileExtensions:
        - xtf
  - id: xtf_diff
    implementation: Geopilot.Pipeline.Processes.XtfDiff.XtfDiffProcess
pipelines:
  - id: xtf_diff_previous_delivery
    display_name:
      de: XTF-Vergleich mit einer früheren Lieferung
      en: XTF comparison with a previous delivery
    start_inputs:
      - id: previous_state
        type: previous_delivery_asset_select
        display_name:
          de: Früherer Stand
          en: Previous state
          fr: État précédent
          it: Stato precedente
        config:
          fileExtensions:
            - xtf
          deliveringStep: xtf_matching
    steps:
      - id: xtf_matching
        display_name:
          de: XTF-Zuordnung
          en: XTF matching
        process_id: xtf_matcher
        input:
          files: "${upload()}"
        output_actions:
          - property: XtfFiles
            actions:
              - Delivery
      - id: comparison
        display_name:
          de: Vergleich
          en: Comparison
        process_id: xtf_diff
        conditions:
          pre:
            skip_conditions:
              - expression: "[start_input.previous_state] == null"
                message:
                  de: "Übersprungen, weil kein früherer Stand gewählt ist."
                  en: "Skipped because no previous state was selected."
        input:
          oldXtf: "${start_input(previous_state)}"
          newXtf: "${step_output(xtf_matching.XtfFiles)}"
        output_actions:
          - property: Diff
            actions:
              - Download
```

- `start_inputs[X].id`: Die ID der Starteingabe, eindeutig in der Pipeline. Sie besteht aus Kleinbuchstaben, Ziffern und `_`, beginnt mit einem Buchstaben oder einer Ziffer und hat höchstens 128 Zeichen. Schritte und Conditions nennen die Starteingabe mit dieser ID.
- `start_inputs[X].type`: Der Typ. Er bestimmt, wer antwortet, welche Antworten erlaubt sind und welchen Wert ein Schritt bekommt. geopilot kennt den Typ `previous_delivery_asset_select`: eine Datei einer früheren Lieferung zum selben Mandat.
- `start_inputs[X].display_name`: Der Anzeigename, in den Sprachen wie bei Schritten.
- `start_inputs[X].config`: Optional. Die Schlüssel legt der Typ fest, geschrieben werden sie wie in `default_config`. Bei `previous_delivery_asset_select` filtern sie, welche Dateien einer Lieferung zur Wahl stehen. Die Filter gelten zusammen, und ein leerer Filter schränkt nichts ein:
  - `fileExtensions`: Die erlaubten Endungen, ohne Punkt. Gross- und Kleinschreibung zählt nicht.
  - `deliveringStep`: Ein Schritt derselben Pipeline, der Dateien in die Lieferung gibt (Action `Delivery`). Zur Wahl stehen nur Dateien, die dieser Schritt in der früheren Lieferung geliefert hat. Es zählt die ID des Schritts, auch wenn die frühere Lieferung mit einer anderen Pipeline lief. Lieferungen ohne [Protokoll](../../GLOSSARY.md#protokoll) fallen damit weg.

Bei `previous_delivery_asset_select` bekommt ein Schritt mit Antwort die Datei als `IPipelineFile`. geopilot holt sie erst, wenn ein Schritt sie liest, und jeder Schritt bekommt seine eigene Kopie. Der Schritt scheitert, wenn die Datei dann nicht mehr da ist, etwa weil die Lieferung gelöscht wurde.

Ohne Antwort hat eine Starteingabe keinen Wert und verhält sich wie ein übersprungener Schritt: In einer Liste von Quellen entfällt sie, und ein einzelner Parameter bekommt `null`, wenn er es zulässt. Sonst scheitert der Schritt mit einer Meldung, die die Starteingabe nennt.

Eine Condition sieht eine Starteingabe als `[start_input.id]`, also ihren Wert oder `null`. Ist der Wert eine Datei, sind wie bei Dateien aus Schritten nur `== null` und `!= null` vorgesehen. Die Condition holt die Datei nicht. Kein Schritt darf die ID `start_input` haben, denn Conditions verweisen so auf Starteingaben.

Bei `previous_delivery_asset_select` antwortet die Person, die die Verarbeitung startet. Sie wählt eine Datei aus einer Lieferung zum selben Mandat, die nicht gelöscht ist und zu einer ihrer Organisationen gehört, auch aus einer Lieferung einer Kollegin oder eines Kollegen. geopilot prüft jede Antwort beim Start mit dieser Regel und lehnt den Start sonst mit `400` ab. Ohne Anmeldung und für einen Maschinen-Client ist nichts wählbar, ihre Verarbeitungen laufen ohne Antworten. Die Antworten hält das [Protokoll](../Ausfuehrungsprotokoll.md) beim Start fest. Ein Plugin-Test übergibt sie selbst, siehe [Integrationstests im Plugin-Repository](pluginSystem.md#integrationstests-im-plugin-repository).

## Schreibhilfe im Editor

Für Pipeline-Definitionen gibt es das JSON-Schema [`pipeline-definition.schema.json`](pipeline-definition.schema.json). In VS Code mit der Erweiterung [YAML von Red Hat](https://marketplace.visualstudio.com/items?itemName=redhat.vscode-yaml) schlägt der Editor damit Schlüssel und Werte vor, zeigt beim Hovern eine Erklärung auf Englisch und markiert Fehler in der Struktur. Bei `implementation` schlägt er die Prozesse und Kanäle von geopilot vor, bei `display_name` und `message` die Sprachen `de`, `fr`, `it` und `en`. Bei den Prozessen bleiben Klassen aus Plugins erlaubt, bei `display_name` und `message` andere Sprachen.

Eine Definition verweist in ihrer ersten Zeile auf das Schema. Die mitgelieferten Definitionen unter `src/Geopilot.Api/PipelineDefinitions` verweisen mit einem relativen Pfad auf die Datei. Definitionen in anderen Repos, etwa denen der Hostings, verweisen auf die URL, die keine Anmeldung braucht:

```yaml
# yaml-language-server: $schema=https://raw.githubusercontent.com/geowerkstatt/geopilot/main/docs/pipeline/pipeline-definition.schema.json
processes:
```

Das Schema unter `main` folgt dem aktuellen Stand von geopilot. Statt `main` kann in der URL auch der Tag einer Version stehen, wenn eine Umgebung eine ältere Version betreibt und diese das Schema schon enthält. Die Tags haben die Form `v3.2.605`.

Visual Studio schlägt mit dem Verweis ebenfalls Schlüssel vor und markiert Fehler, zeigt aber keine Hover-Texte und keine Klassennamen.

An drei Stellen ist der Editor strenger als geopilot und markiert Formen, die geopilot annimmt:

- Actions in anderer Schreibweise oder als Zahl, etwa `delivery` oder `1`. Der Editor kennt nur `Download`, `Delivery`, `StatusMessage` und `Visualization`.
- Texte als Zahl oder Wahrheitswert, etwa `id: 123` oder `expression: true`.
- `message` als einfacher Text statt als Text pro Sprache. geopilot verwirft einen solchen Text ohne Meldung.

Das Schema ist nur eine Schreibhilfe. Es beschreibt jede Stelle für sich und prüft deshalb keine Referenzen wie `process_id` und `channel_id` und keine doppelten IDs. Ausdrücke in Conditions sind für das Schema nur Text, und die Schlüssel unter `input` kennt es nicht. Das alles prüft geopilot beim Start, siehe [Validierungen](#validierungen). Unter `default_config` und den `..._overwrites` lässt das Schema jeden Schlüssel zu, weil sie vom gewählten Prozess oder Kanal abhängen. Wenn das Schema in einem Randfall von geopilot abweicht, gilt geopilot.

## Validierungen

Zum Programmstart wird validiert, ob die [Pipeline-Definition](../../GLOSSARY.md#pipeline) korrekt ist. Dabei wird geprüft, ob die Definition den Anforderungen entspricht, und ob alle Referenzen korrekt sind. Es werden folgende Validierungen durchgeführt:

- Es muss mindestens ein Prozess vorhanden sein.
- Jeder Prozess muss eine eindeutige ID haben.
- Jeder Prozess muss eine Implementierung haben, welche die Logik des Prozesses enthält. Diese Implementierung muss in der Anwendung vorhanden sein, damit der Prozess verwendet werden kann (entweder als mit geopilot ausgelieferter Prozessor oder als über `Pipeline:Plugins` geladenes Plugin-Assembly).
- Es muss mindestens eine Pipeline vorhanden sein.
- Jede Pipeline muss eine eindeutige ID haben.
- Jeder Schritt muss eine eindeutige ID innerhalb der Pipeline haben.
- Jeder Schritt muss eine gültige Referenz auf einen Prozess haben, welcher in der Liste der Prozesse definiert ist.
- Eine Input-Referenz `${step_output(stepId.PropertyName)}` muss syntaktisch korrekt sein und auf einen in der Pipeline definierten Schritt zeigen.
- Eine Input-Referenz darf nur auf vorgängige Schritte zeigen und nicht auf Schritte, welche nach dem aktuellen Schritt kommen.
- Ob die referenzierte Property auf dem Ergebnistyp des referenzierten Schrittes existiert und sich in den Zielparameter binden lässt, wird beim Laden geprüft, sobald sich dieser Ergebnistyp auflösen lässt. Lässt er sich nicht auflösen, bleibt die Referenz ungeprüft, damit eine gültige Pipeline nie fälschlich abgelehnt wird; ein falscher Name fällt dann erst zur Laufzeit auf und lässt den Schritt fehlschlagen.
- Jeder Input-Schlüssel muss einen Parameter der Run-Methode des Prozesses treffen (der `CancellationToken` wird nicht über den Input verdrahtet). Ein Schlüssel, welcher keinen solchen Parameter trifft, lässt die Validierung fehlschlagen.
- Ein als Literal geschriebener Input-Wert muss sich in den Typ des Zielparameters konvertieren lassen.
- Eine Datei-Referenz `${file(pfad)}` muss einen relativen Pfad ohne `..`-Segmente verwenden, so dass sie nicht aus dem Ressourcen-Verzeichnis ausbrechen kann.
- Der Zielparameter einer Datei-Referenz muss ein `IPipelineFile` (oder eine Liste davon) entgegennehmen, und die referenzierte Datei muss im konfigurierten Ressourcen-Verzeichnis vorhanden sein.
- Jede [Starteingabe](#starteingaben) einer Pipeline braucht eine eindeutige ID, einen Typ, den geopilot kennt, und einen Anzeigenamen. Die ID besteht aus Kleinbuchstaben, Ziffern und `_`, beginnt mit einem Buchstaben oder einer Ziffer und hat höchstens 128 Zeichen. Ihre `config` darf nur Schlüssel ihres Typs enthalten.
- Bei einer Starteingabe nennt `fileExtensions` Endungen ohne Punkt, und `deliveringStep` nennt einen Schritt derselben Pipeline, der eine Property mit der Action `Delivery` taggt.
- Eine Input-Referenz `${start_input(id)}` und ein Parameter `[start_input.id]` in einer Condition müssen eine Starteingabe derselben Pipeline nennen. Kein Schritt darf die ID `start_input` haben.
- Jede Starteingabe muss ein Schritt mit `${start_input(id)}` als Input lesen. Eine Starteingabe, die nur eine Condition nennt, lehnt geopilot ab, denn niemand läse die Antwort.
- Der Zielparameter einer Starteingabe vom Typ `previous_delivery_asset_select` muss ein `IPipelineFile` (oder eine Liste davon) entgegennehmen.
- Jede Condition muss eine nicht leere `expression` haben.
- Innerhalb der `output_actions` eines Schrittes darf dieselbe `property` nicht mehrfach vorkommen.
- Ein Schritt darf höchstens eine Property mit der Action `StatusMessage` taggen.
- Eine in den `output_actions` referenzierte Property muss auf dem Ergebnistyp existieren und lesbar sein, und ihr deklarierter Typ muss zur Action passen: `Download` und `Delivery` verlangen ein `IPipelineFile` oder eine Sammlung davon, `StatusMessage` einen `LocalizedText` oder ein `Dictionary<string, string>`, `Visualization` ein `IVisualization`.
- Jeder Pflicht-Parameter eines Prozessors muss mit einem Wert konfiguriert sein, siehe [Parameter-Typen](#parameter-typen); ein Schlüssel ohne Wert (leer, `~` oder `null`) gilt als nicht gesetzt. Ein konfigurierter Wert muss sich in den Typ des Parameters konvertieren lassen.
- Ein Schritt darf nur Konfigurationsparameter überschreiben, welche auf der `default_config` des Prozesses definiert sind.
- Die Pipeline-Definition darf keinen Konfigurationsschlüssel setzen, welcher bereits in der Basis-Konfiguration (`Pipeline:ProcessConfigs`) gesetzt ist, siehe [Kollision mit der Basis-Konfiguration](#kollision-mit-der-basis-konfiguration).
- Die Pipeline-Definition darf keinen Parameter setzen, den ein Prozess als geheim kennzeichnet, und geheim kann nur ein Text sein, siehe [Geheime Werte](#geheime-werte).
- Die [Kanäle](../../GLOSSARY.md#kanal) unter `channels` und die [Reaktions-Sätze](../../GLOSSARY.md#reaktions-satz) unter `reaction_sets` werden geprüft, wie unter [Reaktionen nach dem Abschluss](#prüfung-beim-start) beschrieben.

## Konfiguration eines Pipeline-Prozessors

Die Konfiguration eines Pipeline-Prozessors erfolgt über die Appsettings von geopilot und über die [Pipeline-Definition](../../GLOSSARY.md#pipeline). Die Namen der Konfiguration müssen der Dokumentation des jeweiligen Prozessors entnommen werden. Der Name der Konfiguration entsprich dabei immer dem Namen des Konstruktorparameters des Prozessors. Ein Prozessor muss genau einen `public` Konstruktor besitzen.

### Konfigurationsmöglichkeiten

Eine Konfiguration besteht immer aus einem Key-Value-Paar, wobei der Key der Name der Konfiguration ist, und der Value der Wert der Konfiguration ist. Die Konfigurationsparameter aus den unterschiedlichen Quellen (Appsettings, Standard-Konfiguration - auf dem Prozessor, überschriebene Konfiguration - auf dem Schritt) werden zu einer Konfiguration zusammengeführt, aber mit klarer Priorität und Restriktionen.

#### Parameter-Typen

Alle Typen von Konfigurationsparameter sind sowohl als Pflicht, als auch als optionale Parameter möglich. Ist ein Pflicht-Parameter in der Initialisierung eines Prozessors definiert, und kann dieser Parameter nicht aus der Konfiguration bezogen werden, startet die Anwendung nicht; ein Schlüssel ohne Wert (leer, `~` oder `null`) gilt dabei als nicht gesetzt. Optionale Parameter können in der Initialisierung eines Prozessors weggelassen werden, und müssen somit nicht zwingend aus der Konfiguration bezogen werden. Damit der Parameter korrekt der Initialisierung eines Prozessors zugeordnet werden kann, müssen sowohl der Name als auch der Typ des Parameters übereinstimmen.

Es gibt folgende mögliche Typen von Konfigurationsparametern:

- `string`: Ein String-Parameter, welcher einen beliebigen Text enthalten kann. Beispiel: Basis-URL eines Drittanbieter-Services, Filename eines durch den Prozessor generierten Files, Validierungsprofil, ...
- `int`: Ein Integer-Parameter, welcher eine Ganzzahl enthält. Beispiel: Poll-Intervall in Millisekunden, Anzahl der zu verarbeitenden Objekte, ...
- `double`: Ein Double-Parameter, welcher eine Gleitkommazahl enthält. Beispiel: Schwellenwert, ...
- `bool`: Ein Bool-Parameter, welcher einen Wahrheitswert (true/false) enthält. Beispiel: Aktivierungsstatus, Debugging-Optionen, ...

#### Appsettings

1. **Prozessor-Typ**: Der vollqualifizierte Prozessor für welchen die Konfiguration gilt. Der Schlüssel ist der Implementierungs-Typ und nicht die Prozess-Id, ein Eintrag gilt also für jeden `processes:`-Eintrag der Pipeline-Definition, welcher diese Implementierung nennt.
2. **Prozessor-Parameter**: Key-Value-Paar der Parameter.

Ein Beispiel für die Konfiguration eines Pipeline-Prozessors in den Appsettings könnte wie folgt aussehen:

```json
{
  "Pipeline": {
    "ProcessConfigs": {
      "Geopilot.Pipeline.Processes.XtfValidation.XtfValidatorProcess": {
        "modelDirs": "https://models.example.com/;https://models.interlis.ch/"
      }
    }
  }
}
```

Im Betrieb wird derselbe Wert in der Regel nicht als JSON, sondern als Umgebungsvariable gesetzt. Der Trenner ist dann `__` statt `:`:

```
Pipeline__ProcessConfigs__Geopilot.Pipeline.Processes.XtfValidation.XtfValidatorProcess__modelDirs=https://models.example.com/;https://models.interlis.ch/
```

Das ist auch das typische Beispiel für die Wahl der Schicht: die Modell-Repositories bestimmen, wogegen validiert wird, gelten pro Umgebung und sollen von einer Pipeline nicht verändert werden können. Sie gehören deshalb in die Basis-Konfiguration und nicht in die Pipeline-Definition.

#### Pipeline-Definition

- `processes[X].default_config`: Standard-Konfiguration für einen Prozess, welche in den Schritten überschrieben werden kann.
- `pipelines[X].steps[X].process_config_overwrites`: Überschreibt die Standard-Konfiguration des Prozesses, um spezifisches Verhalten für diesen Schritt zu definieren.

Ein Beispiel für die Konfiguration eines Pipeline-Prozessors in der Pipeline könnte wie folgt aussehen:
 
```yaml
processes:
  - id: xtf_validator
    implementation: Geopilot.Pipeline.Processes.XtfValidation.XtfValidatorProcess
    default_config:
      validationProfile: DEFAULT
pipelines:
  - id: xtf_validation
    display_name:
      en: XTF Validation
    steps:
      - id: validation
        display_name:
          en: XTF validation
        process_id: xtf_validator
        process_config_overwrites:
          validationProfile: PROFILE-A
```

### Regeln für die Konfiguration

Die Übernahme eines Konfigurationsparameters ist hierarchisch und wird folgendermassen priorisiert:

1. **Basis-Konfiguration**: Die Basis-Konfiguration eines Prozessors, welche in den Appsettings definiert ist, bildet die Grundlage für die Konfiguration des Prozessors.
2. **Standard-Konfiguration**: Die Standard-Konfiguration, welche in der Pipeline-Definition unter `processes[X].default_config` definiert ist
3. **Schritt-spezifische Konfiguration**: Die Schritt-spezifische Konfiguration, welche in der Pipeline-Definition unter `pipelines[X].steps[X].process_config_overwrites` definiert ist, überschreibt die Standard-Konfiguration für diesen spezifischen Schritt.

Für das Überschreiben von Konfigurationsparametern gelten folgende Einschränkungen:

- Basis-Konfigurationen, welche in den Appsettings definiert sind, können nicht von der Pipeline-Definition überschrieben werden. Ein in der Basis-Konfiguration definierter Wert ist somit fix und unveränderbar; der Versuch, ihn aus der Definition zu setzen, lässt die Applikation nicht starten (siehe [Kollision mit der Basis-Konfiguration](#kollision-mit-der-basis-konfiguration)). Ein Beispiel für einen solchen Konfigurationsparameter ist die Basis-URL eines Drittanbieter-Services, welcher für die gesamte Umgebung gilt (Development, Acceptance, Prod, ...). Um die gleiche Pipeline auf den verschiedenen Umgebungen mit unterschiedlichen Basis-URLs verwenden zu können, sollte dieser Parameter in den Appsettings definiert werden und nicht in der Pipeline-Definition.
- Das Überschreiben von Konfigurations-Parameter wird in den Schritten unter `pipelines[X].steps[X].process_config_overwrites` vorgenommen. Um ein Konfigurationsparameter zu überschreiben muss dieser Parameter auf der Standard-Konfiguration des Prozesses definiert sein (`processes[X].default_config`). Es ist somit nicht möglich, neue Konfigurationsparameter in den Schritten zu definieren, welche nicht bereits in der Standard-Konfiguration definiert sind.

Zu den Typen: Listen können nur in der Pipeline-Definition angegeben werden, die Appsettings-Ebene trägt nur Einzelwerte. Ein Parameter, der unveränderbar sein soll und trotzdem mehrere Werte braucht, wird deshalb als Einzelwert entworfen (der Prozessor `xtf_validator` nimmt seine Modell-Repositories zum Beispiel als semikolon-getrennten Wert).

#### Kollision mit der Basis-Konfiguration

Die Unveränderbarkeit der Basis-Konfiguration ist keine stille Vorrangregel, sondern wird beim Laden der Pipeline-Definition durchgesetzt: Steht derselbe Schlüssel in der Basis-Konfiguration **und** in der Pipeline-Definition (in `default_config` oder in `process_config_overwrites`), startet die Applikation nicht. Die Meldung nennt beide Orte:

```
errors in pipeline definition:
PipelineProcessConfig: Process configuration collision for implementation
'Geopilot.Pipeline.Processes.XtfValidation.XtfValidatorProcess': the key 'validationProfile' is set in the
base configuration (app settings 'Pipeline:ProcessConfigs:Geopilot.Pipeline.Processes.XtfValidation.XtfValidatorProcess:validationProfile',
environment variable 'Pipeline__ProcessConfigs__Geopilot.Pipeline.Processes.XtfValidation.XtfValidatorProcess__validationProfile')
and in the pipeline definition ('processes[id=xtf_validator].default_config.validationProfile'). The base
configuration cannot be overridden. Remove the key from the pipeline definition, or remove it from the base
configuration if the value has to be set per pipeline.
```

Zu entfernen ist im Regelfall der Eintrag in der Pipeline-Definition, denn die Basis-Konfiguration ist bewusst nicht übersteuerbar. Soll der Wert dagegen pro Pipeline unterschiedlich sein, gehört er umgekehrt nicht in die Basis-Konfiguration. Die beiden Schichten werden typischerweise von verschiedenen Personen gepflegt (die Basis-Konfiguration im Hosting, die Definition in der gemounteten YAML), deshalb nennt die Meldung sowohl die Umgebungsvariable als auch den Pfad in der Definition.

Dass eine Kollision die Applikation anhält, statt dass die Basis-Konfiguration einfach gewinnt, ist Absicht: Ein Schlüssel gehört genau einer Schicht. Betriebs- und sicherheitsrelevante Parameter (URLs, Pfade, Hosts, Tokens, Timeouts) gehören ausschliesslich in die Basis-Konfiguration, wo keine Pipeline-Definition sie erreicht; alles, was pro Pipeline oder pro Schritt variiert, gehört ausschliesslich in die Definition. Steht ein Schlüssel auf beiden Schichten, ist diese Zuordnung falsch. Würde die Basis-Konfiguration stattdessen nur mit einer Warnung gewinnen, bliebe der Schlüssel über die `default_config` weiterhin als überschreibbar deklariert, und sobald die Basis-Konfiguration einmal fehlt (neue Umgebung, aufgeräumtes Compose-File), wäre er ohne Codeänderung überschreibbar.

#### Geheime Werte

Einen Parameter, der einen geheimen Wert nimmt, etwa einen Token oder ein Passwort, kennzeichnet ein Prozess oder ein Kanal mit `[SecretConfigValue]` (siehe [Plugin System](pluginSystem.md#geheime-werte)). Ein solcher Parameter nimmt seinen Wert nur aus der Basis-Konfiguration, am besten aus einer Umgebungsvariable oder einem Vault. Setzt ihn die Pipeline-Definition, startet die Applikation nicht, auch wenn die Basis-Konfiguration ihn gar nicht setzt:

- bei einem Prozess in `default_config` oder in `process_config_overwrites`. Geprüft wird jeder Prozess unter `processes`, auch einer, den kein Schritt verwendet.
- bei einem Kanal in seiner `default_config` oder in den `channel_config_overwrites` einer Reaktion. Geprüft wird jeder Kanal, den eine Reaktion verwendet. Als Wert des Mandats lässt sich ein geheimer Parameter nicht deklarieren.

Geheim kann nur ein Text sein (`string`), eine Kennzeichnung an einem anderen Typ hält den Start ebenfalls an.

Wo geopilot eine Konfiguration festhält, im Definitions-Snapshot eines Laufs wie in der Konfiguration eines Zustellversuchs (siehe [Ausführungsprotokoll](../Ausfuehrungsprotokoll.md)), steht ein gesetzter geheimer Wert nur als `**********`; der Schlüssel bleibt, damit sichtbar ist, dass ein Wert gesetzt war. Ein leerer Wert bleibt leer. Nennt ein geheimer Parameter eines Kanals eine Datei, hält das Protokoll auch keinen Hash ihres Inhalts fest. Die eingebauten Prozesse haben keinen geheimen Parameter, das Passwort des [Mail-Kanals](Kanaele/mail.md) ist einer.

#### Dateien als Konfiguration

Ein Konfigurationsparameter vom Typ `IPipelineFile` nennt eine **Datei, die das Deployment mitbringt**. Konfiguriert wird ihr Pfad relativ zum Ressourcen-Verzeichnis (Appsettings `Storage:ResourcesDirectory`), also derselben Wurzel, gegen die eine `${file(...)}`-Referenz im `input` auflöst:

```json
{
  "Pipeline": {
    "ProcessConfigs": {
      "Geopilot.Pipeline.Processes.XtfValidation.XtfValidatorProcess": {
        "modelRepository": "model-repository.zip"
      }
    }
  }
}
```

Der Pfad muss innerhalb der Wurzel liegen und eine existierende Datei nennen, sonst startet die Applikation nicht. Der Unterschied zum `${file(...)}`-Input ist nicht die Datei, sondern wer sie bestimmt: als Konfiguration lässt sie sich in der Basis-Konfiguration unveränderbar festlegen, als Input wählt sie der Autor der Pipeline-Definition pro Schritt. Für eine konstante Datei, die nicht aus dem Ergebnis eines vorherigen Schrittes stammen kann, ist die Konfiguration der richtige Ort.

### Beispiel einer Instanziierung eines Prozessors mit Konfigurationsparametern

Das folgende Beispiel zeigt die Initialisierung des `XtfValidatorProcess`, welcher mit geopilot ausgeliefert wird. Es werden die Konfigurationsparameter `validationProfile`, `refMapping`, `modelDirs`, `allObjectsAccessible`, `pluginIds`, `toolVersion` und `refMappingFromPortal` übergeben, alle optional; was sie bewirken, beschreibt [XTF Validierung](Prozessoren/xtf-validierung.md). Alle sind Einzelwerte und lassen sich damit in beiden Schichten setzen, `modelDirs` und `pluginIds` als semikolon-getrennter Wert.

Zwei weitere, `modelRepository` und `refMappingFile`, sind vom Typ `IPipelineFile` und nennen je eine Datei des Deployments, siehe [Dateien als Konfiguration](#dateien-als-konfiguration).

Der `logger` ist nicht Teil der Konfiguration, sondern wird von geopilot bereitgestellt, um innerhalb des Prozesses wichtige Informationen zu loggen. Es wird empfohlen den Logger von geopilot zu verwenden, anstatt einen eigenen Logger zu erstellen, um die Konsistenz der Logs zu gewährleisten und die Logs korrekt in die Log-Management-Lösung von geopilot zu integrieren.

Der `pipelineFileManager` ist ebenfalls nicht Teil der Konfiguration, sondern wird von geopilot bereitgestellt, um das Erstellen von Dateien innerhalb der Pipeline zu ermöglichen. Dabei wir sichergestellt, dass Dateien, welche mit dem `pipelineFileManager` erstellt wurden, nach dem Terminieren der Pipeline wieder abgeräumt werden.

Der `ilivalidatorClient` wird ebenso von geopilot bereitgestellt und ruft den konfigurierten ilitools-wrapper auf. Prozessoren, welche INTERLIS-Werkzeuge brauchen, fordern einen solchen Client im Konstruktor an, anstatt selbst einen Dienst anzusprechen.

Auch `refMappings` ist keine Konfiguration, sondern ein [Binding](../../GLOSSARY.md#binding): geopilot übergibt an diesen Parameter die [Zuordnung der Referenzdaten aus dem Admin-Portal](Prozessoren/xtf-validierung.md#zuordnung-aus-dem-admin-portal), oder `null`, wenn `RefMapping:Enabled` aus ist. Gelesen werden die Einträge beim ersten Abruf in der Verarbeitung, und der Prozessor ruft sie nur ab, wenn der Schritt `refMappingFromPortal: true` setzt. Sein Typ ist intern; ein Plugin bekommt die Zuordnung nicht.

```csharp
public XtfValidatorProcess(
    string? validationProfile,
    string? refMapping,
    string? modelDirs,
    bool? allObjectsAccessible,
    string? pluginIds,
    string? toolVersion,
    IPipelineFile? modelRepository,
    IPipelineFile? refMappingFile,
    bool? refMappingFromPortal,
    IRefMappings? refMappings,
    IIlivalidatorClient ilivalidatorClient,
    IPipelineFileManager pipelineFileManager,
    ILogger logger)
{
}
```

## Conditions

Conditions ermöglichen es, die Ausführung von Schritten und somit der [Pipeline](../../GLOSSARY.md#pipeline) oder die Bereitstellung von Daten zu steuern. Dabei wird eine Condition definiert, welche bei der Ausführung der Pipeline ausgewertet wird. Eine Condition referenziert dabei auf Resultate von vorherigen Schritten.

Beispiel für Conditions in einer Pipeline-Definition:

```yaml
processes:
  - id: xtf_matcher
    implementation: Geopilot.Pipeline.Processes.Matcher.XtfMatcher.XtfMatcherProcess
    default_config:
      fileExtensions:
        - xtf
  - id: xtf_validator
    implementation: Geopilot.Pipeline.Processes.XtfValidation.XtfValidatorProcess
  - id: zip_package_process
    implementation: Geopilot.Pipeline.Processes.ZipPackage.ZipPackageProcess
pipelines:
  - id: xtf_validation
    display_name:
      en: XTF Validation
    steps:
      - id: xtf_matching
        display_name:
          en: XTF matching
        process_id: xtf_matcher
      - id: validation
        display_name:
          en: XTF validation
        process_id: xtf_validator
        conditions:
          post:
            restrict_delivery_conditions:
              - expression: "!([validation.ValidationSuccessful])"
                message:
                  de: "Die Validierung war nicht erfolgreich. Datenlieferung nicht möglich."
                  en: "Validation was not successful. Delivery is not possible."
        input:
          transferFile: "${step_output(xtf_matching.XtfFiles)}"
      - id: zip_package
        display_name:
          en: ZIP package
        process_id: zip_package_process
        conditions:
          pre:
            skip_conditions:
              - expression: "[validation.ErrorLog] != null && [validation.XtfLog] != null"
                message:
                  de: "Schritt übersprungen, da Logs vorhanden."
                  en: "Step skipped because logs exist."
            fail_conditions:
              - expression: "[validation.ErrorLog] != null && [validation.XtfLog] != null"
                message:
                  de: "Schritt fehlgeschlagen, da Logs vorhanden."
                  en: "Step failed because logs exist."
          post:
            fail_conditions:
              - expression: "[zip_package.ZipPackage] == null"
                message:
                  de: "Zip-Paket konnte nicht erstellt werden."
                  en: "Zip package could not be created."
        input:
          input:
            - "${step_output(validation.ErrorLog)}"
            - "${step_output(validation.XtfLog)}"
```

### Syntax der Expressions

Als Basis dient [NCalc](https://ncalc.github.io/ncalc/articles/index.html). Dabei muss beachtet werden, dass die Expression ein Boolscher Ausdruck sein muss, welcher bei der Auswertung entweder zu `true` oder `false` ausgewertet wird. Es können dabei die Resultate von vorherigen Schritten referenziert werden, indem auf die Schritt-ID (`steps.id`) und den Property-Namen des Outputs (`step.PropertyName`) verwiesen wird. Diese referenzierten Parameter können dann in der Expression verwendet werden, um die Condition zu definieren. Parameter werden dabei in eckigen oder geschweiften Klammern referenziert (`[step.result]` oder `{step.result}`). Eine [Starteingabe](#starteingaben) heisst in einer Condition `[start_input.id]`.

Folgende Syntax-Elemente können in den Expressions verwendet werden:

- AND- oder OR-Logik: `&&` oder `and` für AND, `||` oder `or` für OR
- Negieren: `!`, `-` oder `not`
- Vergleichsoperatoren: `==`, `!=`, `<`, `>`, `<=`, `>=`
- Klammern zur Gruppierung von Bedingungen: `(...)`

Eine Detaillierte Übersicht über die Syntax-Elemente und deren Verwendung kann in der [NCalc-Dokumentation](https://ncalc.github.io/ncalc/articles/index.html) nachgeschlagen werden.

#### Funktionen

Zusätzlich zu den Standard-NCalc-Funktionen stellt geopilot folgende eigene Funktionen bereit:

- `Length(parameter)`: Gibt die Anzahl Elemente einer Sammlung (Array oder Collection) zurück. Kann verwendet werden, um die Grösse von Resultaten vorheriger Schritte zu prüfen. Ein `null`-Parameter ergibt 0, was insbesondere den Output eines übersprungenen Schrittes abdeckt. Ist der Parameter weder `null` noch ein Array bzw. eine Collection, wird ein Fehler geworfen.

#### Beispiele für die Syntax

- Einfache Condition: `[validation.ValidationSuccessful] == true`
- Mehrere Bedingungen: `[validation.ValidationSuccessful] == true && [validation.ErrorLog] == null`
- Bedingung mit OR-Logik: `[validation.ValidationSuccessful] == true || [validation.ErrorLog] == null`
- Bedingung Klammern: `[validation.ValidationSuccessful] == true && ([validation.ErrorLog] == null || [validation.XtfLog] == null)`
- Anzahl Elemente prüfen: `Length([xtf_matching.XtfFiles]) == 1`
- Kombination mit Length: `Length([xtf_matching.XtfFiles]) > 0 && [validation.ValidationSuccessful] == true`
- Starteingabe ohne Antwort: `[start_input.previous_state] == null`

### Conditions auf Schritten

Conditions auf Schritten ermöglichen es, die Ausführung eines Schrittes zu steuern. Jede Condition ist ein Objekt mit den folgenden Eigenschaften:

- `expression`: Der boolsche Ausdruck, welcher ausgewertet wird (Pflichtfeld).
- `message`: Ein optionaler lokalisierter Text (`LocalizedText`, Key = Sprachcode, Value = Nachricht). Diese Nachrichten werden als Statusnachricht des Schrittes bereitgestellt.
- `id`: Eine optionale stabile Kennung der Condition (z.B. `validation-failed`). Sie wird im [Ausführungsprotokoll](../Ausfuehrungsprotokoll.md) mit dem Auswertungsergebnis festgehalten, womit der Grund für einen Schritt-Ausgang maschinenlesbar referenzierbar ist, unabhängig vom Wortlaut der `message` und vom exakten Ausdruck. Innerhalb eines Schrittes muss die Kennung eindeutig sein (über alle Condition-Listen des Schrittes hinweg, beim Start geprüft); die Wiederverwendung derselben Kennung auf anderen Schritten oder Pipelines ist erlaubt und für dieselbe fachliche Regel erwünscht. Sie sollte stabil und sprechend gewählt und bei inhaltlichen Änderungen der Condition beibehalten werden.

Beispiel:

```yaml
restrict_delivery_conditions:
  - id: validation-failed
    expression: "!([validation.ValidationSuccessful])"
    message:
      de: "Die Validierung war nicht erfolgreich."
      en: "Validation was not successful."
```

Es können pro Bedingungstyp (`skip_conditions`, `fail_conditions`, `restrict_delivery_conditions`, `warn_conditions`) mehrere Conditions definiert werden. Die Conditions werden mit ODER-Logik ausgewertet: Trifft mindestens eine Condition zu, wird die entsprechende Aktion (Skip, Error, DeliveryRestriction oder Warning) ausgelöst. Dabei werden **alle** zutreffenden Conditions gesammelt und deren Nachrichten pro Sprache kommasepariert zusammengeführt.

#### PRE-Condition

In einer PRE-Condition wird vor der Ausführung eines Schrittes ausgewertet und entschieden, ob der Schritt ausgeführt oder mit einem Fehler abgebrochen werden soll. Die `fail_conditions` werden dabei vor den `skip_conditions` ausgewertet. Trifft eine Condition zu, resultiert das in den folgenden möglichen Szenarien:

- **Skipped**: Schritt wird aufgrund einer `skip_conditions`-Condition übersprungen und nicht ausgeführt. In der Pipeline wird ein übersprungener Schritt und ein erfolgreich abgeschlossener Schritt gleich behandelt. Es ist somit möglich, dass ein Schritt übersprungen wird, und die Pipeline trotzdem mit Erfolg abschliesst. Ein übersprungener Schritt liefert keine Outputs: Nachfolgende Schritte dürfen seine Outputs referenzieren, erhalten dann aber keinen Wert (siehe [Aufbau der Pipeline-Definition](#wie-ist-eine-pipeline-definition-aufgebaut)), und in einer Condition wird ein solcher Output als `null` ausgewertet.
- **Error**: Schritt wird aufgrund einer `fail_conditions`-Condition mit einem Fehler abgebrochen. Dies führt dazu, dass die gesamte Pipeline mit einem Fehler abschliesst, und die darauffolgenden Schritte nicht mehr ausgeführt werden.

#### POST-Condition

In einer POST-Condition wird nach der Ausführung eines Schrittes ausgewertet, wie der Schritt abgeschlossen wird. Es gibt drei Bedingungstypen mit fester Priorität:

- `fail_conditions`: Trifft eine zu, wird der Schritt mit `Error` abgebrochen; die Pipeline schlägt fehl und die darauffolgenden Schritte werden nicht mehr ausgeführt.
- `restrict_delivery_conditions`: Trifft keine `fail_conditions`, aber mindestens eine `restrict_delivery_conditions`-Condition zu, schliesst der Schritt mit `DeliveryRestriction` ab. Der Schritt gilt nicht als Fehler, die Pipeline läuft normal weiter, die produzierten Daten dürfen aber nicht geliefert werden. Damit lassen sich datenabhängige Lieferbedingungen ausdrücken (z.B. eine nicht erfolgreiche Validierung), welche die [Lieferung](../../GLOSSARY.md#lieferung) verhindern, ohne die Pipeline abzubrechen.
- `warn_conditions`: Trifft keine `fail_conditions` und keine `restrict_delivery_conditions`, aber mindestens eine `warn_conditions`-Condition zu, schliesst der Schritt mit `Warning` ab. Der Schritt gilt nicht als Fehler, die Pipeline läuft normal weiter. Damit lassen sich Probleme sichtbar machen, ohne die Pipeline abzubrechen. Die Datenlieferung wird dadurch nicht verhindert.

Die Precedence ist somit `Error` (fail) vor `DeliveryRestriction` (restrict_delivery) vor `Warning` (warn) vor `Success`.

```yaml
restrict_delivery_conditions:
  - expression: "!([validation.ValidationSuccessful])"
    message:
      de: "Die Validierung war nicht erfolgreich. Datenlieferung nicht möglich."
      en: "Validation was not successful. Delivery is not possible."
      fr: "La validation n'a pas réussi. La livraison n'est pas possible."
      it: "La validazione non è riuscita. La consegna non è possibile."
```

#### Statusnachrichten aus Conditions

Wenn zutreffende Conditions eine `message`-Eigenschaft besitzen, werden deren Nachrichten als Statusnachricht des Schrittes bereitgestellt. Dies ermöglicht es, den Anwendern in der Benutzeroberfläche lokalisierte Hinweise anzuzeigen, warum ein Schritt übersprungen oder fehlgeschlagen ist. Bei mehreren zutreffenden Conditions werden die Nachrichten pro Sprachcode kommasepariert zusammengeführt.

Hat eine zutreffende Bedingung aus `fail_conditions` keine `message`, sieht der Lieferant nur einen festen [Fehlerhinweis](../../GLOSSARY.md#fehlerhinweis) mit der Referenz für den Support, nicht den Grund. Welche Bedingung gegriffen hat, steht nur im [Ausführungsprotokoll](../Ausfuehrungsprotokoll.md).

Beispiel einer Condition mit Nachricht:

```yaml
fail_conditions:
  - expression: "Length([xtf_matching.XtfFiles]) != 1"
    message:
      de: "Es muss genau eine XTF-Datei hochgeladen werden."
      en: "Exactly one XTF file must be uploaded."
      fr: "Exactement un fichier XTF doit être téléchargé."
      it: "Deve essere caricato esattamente un file XTF."
```

### Einschränkungen für die Datenlieferung (Delivery Restrictions)

Ob die produzierten Daten geliefert werden dürfen, wird über den Schritt-Status `DeliveryRestriction` gesteuert. Ein Schritt, dessen `restrict_delivery_conditions`-POST-Condition zutrifft (siehe [POST-Condition](#post-condition)), schliesst mit `DeliveryRestriction` ab. Dieser Status verdichtet sich auf die Pipeline (der Pipeline-Status wird `DeliveryRestriction`), womit die Datenlieferung nicht möglich ist. Der Default ist, dass eine Datenlieferung möglich ist; sie wird nur verhindert, wenn mindestens ein Schritt sie einschränkt oder die Pipeline fehlschlägt bzw. abgebrochen wird.

Die Einschränkung wird auf dem Schritt definiert, der den ausschlaggebenden Wert produziert (typischerweise die Validierung). Die Bedingung verwendet dieselbe Objektstruktur wie die übrigen Conditions (`expression` und optionale `message`) und referenziert Werte im gleichen Scope wie andere POST-Conditions (eigene Outputs und Outputs früherer Schritte). Die Nachrichten aller zutreffenden Einschränkungen werden pro Sprache kommasepariert zusammengeführt und dem Anwender in der Benutzeroberfläche als Grund angezeigt.

Beispiel:

```yaml
steps:
  - id: validation
    process_id: xtf_validator
    conditions:
      post:
        restrict_delivery_conditions:
          - expression: "!([validation.ValidationSuccessful])"
            message:
              de: "Die Validierung war nicht erfolgreich. Datenlieferung nicht möglich."
              en: "Validation was not successful. Delivery is not possible."
              fr: "La validation n'a pas réussi. La livraison n'est pas possible."
              it: "La validazione non è riuscita. La consegna non è possibile."
    # ...
```

> **Hinweis:** Schlägt die Pipeline fehl (Status `Failed`) oder wird sie abgebrochen (Status `Cancelled`), wird die Datenlieferung automatisch verhindert, unabhängig von den `restrict_delivery_conditions`.

## Reaktionen nach dem Abschluss

Ist eine [Lieferung](../../GLOSSARY.md#lieferung) abgeschlossen, also das [Löschfenster](../../GLOSSARY.md#löschfenster) des Lieferanten vorbei, kann geopilot sie weitergeben, etwa in eine Ablage, aus der die Systeme des Empfängers sie übernehmen, und darüber benachrichtigen. Sind alle [Weitergaben](../../GLOSSARY.md#weitergabe) erfolgreich, ist sie weitergegeben; erst dann folgen die [Benachrichtigungen](../../GLOSSARY.md#benachrichtigung). Was dabei geschieht, beschreiben benannte [Reaktions-Sätze](../../GLOSSARY.md#reaktions-satz) unter `reaction_sets`. Jede [Reaktion](../../GLOSSARY.md#reaktion) verweist auf einen [Kanal](../../GLOSSARY.md#kanal) unter `channels`, so wie ein Schritt auf einen Prozess unter `processes`. Ein Mandat wählt einen Reaktions-Satz per Id, so wie es seine [Pipeline](../../GLOSSARY.md#pipeline) wählt, und füllt die Werte, die der Reaktions-Satz von ihm verlangt; in der Administration geschieht beides im Abschnitt Reaktionen des Mandats. Wie die Reaktionen im Betrieb laufen und sich einstellen lassen, beschreibt [Reaktionen betreiben](../Reaktionen.md).

```yaml
channels:
  - id: ablage
    implementation: Geopilot.Pipeline.Channels.FileDrop.FileDropChannel
reaction_sets:
  - id: ablage
    display_name:
      de: Ablage
      fr: Dépôt
      it: Deposito
      en: File drop
    transfers:
      - id: ablage
        display_name:
          de: Ablage
          fr: Dépôt
          it: Deposito
          en: File drop
        channel_id: ablage
        mandate_config:
          - key: subfolder
            display_name:
              de: Unterordner der Ablage
              fr: Sous-dossier du dépôt
              it: Sottocartella del deposito
              en: Subfolder of the file drop
```

- `channels`: Liste von Kanälen, welche in den Reaktionen verwendet werden können.
  - `channels[X].id`: Die eindeutige ID des Kanals, welche in den Reaktionen referenziert werden kann.
  - `channels[X].implementation`: Die Implementierung des Kanals, siehe [Kanäle](#kanäle).
  - `channels[X].default_config`: Optionale Standard-Konfiguration des Kanals, welche in den Reaktionen überschrieben werden kann. Welche Parameter ein Kanal kennt, steht auf seiner Seite.
- `reaction_sets[X].id`: Die eindeutige Id des Reaktions-Satzes, auf die ein Mandat verweist. Sie besteht aus Kleinbuchstaben, Ziffern, `_` und `-`, beginnt mit einem Buchstaben oder einer Ziffer und hat höchstens 128 Zeichen.
- `reaction_sets[X].display_name`: Der Name des Reaktions-Satzes in den Sprachen der Oberfläche, unter dem die Administration ihn einem Mandat anbietet.
- `reaction_sets[X].transfers`: Optional. Die Weitergaben des Reaktions-Satzes. Sie geben die Lieferung weiter, ohne bestimmte Reihenfolge. Sind alle erfolgreich, gilt die Lieferung als weitergegeben; ohne Weitergaben gilt sie das, sobald das Löschfenster schliesst.
- `reaction_sets[X].notifications`: Optional. Die Benachrichtigungen des Reaktions-Satzes. Sie laufen, sobald die Lieferung weitergegeben ist, also frühestens nach dem Löschfenster, und ändern ihren Zustand nie: Scheitert eine Benachrichtigung, bleibt die Lieferung weitergegeben. Wiederholt werden sie wie die Weitergaben, und die Betriebssicht zeigt sie mit ihnen.
- Ein Reaktions-Satz braucht mindestens eine Reaktion, eine Weitergabe oder eine Benachrichtigung. Beide sind gleich aufgebaut:
  - `id`: Die Id der Reaktion. Sie muss über alle Reaktions-Sätze hinweg eindeutig sein, auch zwischen Weitergaben und Benachrichtigungen, und folgt denselben Regeln wie die Id des Reaktions-Satzes.
  - `display_name`: Der Name der Reaktion in den Sprachen der Oberfläche, unter dem die Administration sie zeigt, etwa auf der Seite einer Lieferung oder im Mandat über den Werten, die sie verlangt. Auf der Seite der Lieferung steht die Id klein darunter, weil Log und Ausführungsprotokoll die Reaktion mit ihr nennen.
  - `channel_id`: Referenz auf die ID des Kanals, welcher die Reaktion ausführt.
  - `channel_config_overwrites`: Optional. Überschreibt die Standard-Konfiguration des Kanals für diese Reaktion, etwa mit einem anderen Unterordner.
  - `mandate_config`: Optional. Die Werte, die das Mandat liefert, je mit dem Namen des Parameters (`key`) und der Beschriftung des Feldes in der Administration (`display_name`). Ein Mandat füllt nur Parameter, die der Kanal dafür vorsieht, und davon nur die, die der Reaktions-Satz hier deklariert. Je nach Parameter zeigt das Formular ein Textfeld, eine Liste von Texten oder einen Schalter; ein Schalter, der nie gesetzt wurde, ist aus.

Ein Kanal bekommt bei jedem Versuch die Dateien der Lieferung und ihre Metadaten: das Mandat, den Zeitpunkt der Abgabe, die Angaben zur Lieferung (Teillieferung, Vorgänger, Bemerkung) und wer sie geliefert hat, bei einer Person also Name und Mail-Adresse. Was davon das Ziel erreicht, steht auf der Seite des Kanals.

Welche Reaktionen eine Lieferung bekommt und mit welchen Werten, steht bei ihrer Erstellung fest. Eine spätere Änderung am Reaktions-Satz oder an den Werten des Mandats gilt erst für neue Lieferungen. Die Basis-Konfiguration liest dagegen jeder Versuch neu.

Im STAC-Katalog erscheint eine Lieferung erst, wenn sie weitergegeben ist, auch für Administratoren, und erst dann lassen sich ihre Dateien herunterladen. Bis dahin nennt sie auch das Item einer späteren Lieferung nicht als Vorgängerversion. Weil die Weitergaben erst nach dem Löschfenster beginnen, ist das frühestens dann der Fall; endet eine mit `Error`, bleibt die Lieferung verborgen. Eine Lieferung ohne Weitergaben erscheint, sobald das Löschfenster schliesst, auch wenn ihr Reaktions-Satz Benachrichtigungen hat.

Wird eine Lieferung gelöscht, enden ihre Reaktionen, die noch nicht erledigt sind, mit dem Zustand `Deleted`, auch eine laufende: Ihr Kanal scheitert an den gelöschten Dateien, oder sein Abschluss wird abgewiesen. Ein Lieferant löscht nur im Löschfenster, dann lief noch keine Reaktion. Hat trotzdem schon eine begonnen, etwa weil das Löschfenster nach der Abgabe verlängert oder das Löschen für Lieferanten erst später eingeschaltet wurde, darf er nicht mehr löschen. Löscht ein Administrator eine Lieferung, die schon weitergegeben ist, bleibt sie beim Ziel. Der Löschdialog der Administration nennt deshalb vorher die erfolgten Weitergaben, und das [Ausführungsprotokoll](../Ausfuehrungsprotokoll.md) hält fest, welche Reaktionen beim Löschen erledigt waren und wer gelöscht hat.

Eine Definition mit `channels` oder `reaction_sets` setzt eine Version von geopilot voraus, welche die Sektionen kennt. Ältere Versionen lehnen sie beim Start ab, deshalb kommt beim Ausrollen zuerst die neue Version und erst danach die Sektionen in die Definition.

### Konfiguration eines Kanals

Ein Kanal wird konfiguriert wie ein Prozessor: Die Namen der Konfiguration entsprechen den Parametern seines Konstruktors, welche auf seiner Seite dokumentiert sind. Die Werte kommen von drei Stellen, und jeder Schlüssel gehört genau einer davon:

1. **Basis-Konfiguration**: In den Appsettings unter `Pipeline:ChannelConfigs`, pro Implementierung wie bei den Prozessoren (siehe [Appsettings](#appsettings)). Was sicherheitsrelevant ist, etwa ein Basisverzeichnis oder Zugangsdaten, gehört hierhin. Zugangsdaten stehen dabei nicht in einer appsettings-Datei, sondern kommen aus einer Umgebungsvariable oder einem Vault (siehe [Mail](Kanaele/mail.md)). Parameter, die ein Kanal dafür vorsieht, etwa das Basisverzeichnis der Ablage, nimmt er nur von hier, ebenso einen geheimen Wert wie das Passwort des Mail-Kanals (siehe [Geheime Werte](#geheime-werte)). Anders als `Pipeline:ProcessConfigs` gelangen diese Werte nicht in den Definitions-Snapshot des Ausführungsprotokolls, und jeder Versuch liest sie neu; dafür hält das Protokoll zu jedem Zustellversuch die Konfiguration fest, mit der sein Kanal lief, geheime Werte maskiert.
2. **Pipeline-Definition**: Die Standard-Konfiguration unter `channels[X].default_config`, welche eine Reaktion unter `channel_config_overwrites` überschreiben kann. Wie bei den Schritten lassen sich nur Schlüssel überschreiben, welche die Standard-Konfiguration definiert.
3. **Mandat**: Nur Parameter, die der Kanal dafür vorsieht, und davon nur die, welche der Reaktions-Satz unter `mandate_config` deklariert.

Wie bei den Prozessoren ist die Basis-Konfiguration unveränderbar: Setzt die Pipeline-Definition einen ihrer Schlüssel, ob in `default_config`, `channel_config_overwrites` oder `mandate_config`, startet die Applikation nicht, mit einer Meldung wie unter [Kollision mit der Basis-Konfiguration](#kollision-mit-der-basis-konfiguration). Ebenso darf ein Wert nicht zugleich in der Standard-Konfiguration des Kanals stehen und vom Mandat kommen. Zugangsdaten gehören weder in die Definition noch an ein Mandat.

Manche Parameter eines Kanals nennen eine Datei aus dem Ressourcen-Verzeichnis, etwa das Template einer Mail. Konfiguriert wird wie bei den Prozessoren ihr Pfad relativ zu `Storage:ResourcesDirectory` (siehe [Dateien als Konfiguration](#dateien-als-konfiguration)), und der Kanal bekommt ihren Text. Welche Parameter das sind, steht auf der Seite des Kanals. Die Datei wird bei jedem [Zustellversuch](../../GLOSSARY.md#zustellversuch) neu gelesen, eine geänderte Datei gilt also auch für Reaktionen, die schon warten.

Eine Ablage mit einem Unterordner, den ein Reaktions-Satz für sich überschreibt:

```yaml
channels:
  - id: ablage
    implementation: Geopilot.Pipeline.Channels.FileDrop.FileDropChannel
    default_config:
      subfolder: allgemein
reaction_sets:
  - id: ablage_kanton_a
    display_name:
      de: Ablage Kanton A
    transfers:
      - id: ablage_kanton_a
        display_name:
          de: Ablage Kanton A
        channel_id: ablage
        channel_config_overwrites:
          subfolder: kanton-a
```

### Prüfung beim Start

Die Kanäle und Reaktions-Sätze werden beim Start geprüft wie die Prozesse und Pipelines. geopilot startet nicht, wenn

- zwei Kanäle oder zwei Reaktions-Sätze dieselbe Id haben oder eine Id einer Reaktion mehr als einmal vorkommt, auch über Reaktions-Sätze hinweg,
- die Id eines Reaktions-Satzes oder einer Reaktion nicht den Regeln oben folgt,
- ein Reaktions-Satz oder eine Reaktion keinen Namen (`display_name`) hat oder ein Reaktions-Satz keine Reaktion, weder eine Weitergabe noch eine Benachrichtigung,
- ein Kanal keine Implementierung hat oder eine Reaktion auf keinen oder einen nicht definierten Kanal verweist,
- der Kanal einer Reaktion unbekannt ist oder nicht genau einen öffentlichen Konstruktor hat,
- die Standard-Konfiguration des Kanals einer Reaktion einen Schlüssel enthält, den der Kanal nicht kennt, oder ein Wert der Pipeline-Definition sich nicht in den Typ des Parameters umwandeln lässt,
- eine Datei, die ein Kanal als Konfiguration bekommt, nicht im Ressourcen-Verzeichnis liegt,
- eine Reaktion einen Schlüssel überschreibt, den die Standard-Konfiguration ihres Kanals nicht definiert,
- `mandate_config` einen Schlüssel zweimal deklariert, einen ohne `display_name`, einen, den der Kanal nicht als Wert des Mandats vorsieht, oder einen, den die Standard-Konfiguration des Kanals bereits setzt,
- die Pipeline-Definition einen Schlüssel setzt, welcher bereits in der Basis-Konfiguration (`Pipeline:ChannelConfigs`) steht, auch bei einem Kanal, den keine Reaktion verwendet, oder einen, den der Kanal nur aus der Basis-Konfiguration nimmt,
- ein Kanal einen geheimen Parameter hat, der keinen Text nimmt oder zugleich ein Wert des Mandats ist,
- ein Wert, den der Kanal zwingend braucht, an keiner der drei Stellen steht, oder sich ein Wert der Basis-Konfiguration nicht in den Typ des Parameters umwandeln lässt,
- der Kanal einer Reaktion seine Konfiguration abweist, etwa der Mail-Kanal ein Template ohne Titel. Dafür baut geopilot jeden Kanal einmal, der ohne Werte vom Mandat auskommt; einen, der welche braucht, prüft erst das Speichern eines Mandats,
- ein Mandat einen Reaktions-Satz gewählt hat, den die Definition nicht mehr enthält,
- ein Mandat einen Reaktions-Satz gewählt hat, das Löschfenster der Lieferanten aber nie schliesst (`Delivery:UploaderDeleteEnabled` ohne `Delivery:DeleteDuration` und ohne `Delivery:DeleteRestrictInterval`), denn dann würde nie eine Reaktion laufen.

Ein Reaktions-Satz lässt sich deshalb erst aus der Definition entfernen, wenn kein Mandat ihn mehr gewählt hat. Werte eines Mandats, die ein Kanal nicht annimmt, etwa weil er nach einem Update einen neuen Wert verlangt, halten den Start nicht an, sondern erscheinen als Warnung im Log, mit Mandat und Reaktion. Das Mandat lässt sich danach nur mit gültigen Werten speichern.

### Kanäle

Jeder Kanal, der mit geopilot ausgeliefert wird, ist in einer eigenen Datei dokumentiert:

- [Ablage](Kanaele/ablage.md)
- [Mail](Kanaele/mail.md)

## Prozesse

Dokumentation der Funktionsweise der Prozesse, welche mit geopilot ausgeliefert werden, und wie sie in den [Pipelines](../../GLOSSARY.md#pipeline) verwendet werden können. Jeder mitgelieferte Prozessor ist in einer eigenen Datei dokumentiert:

- [XTF Matcher](Prozessoren/xtf-matcher.md)
- [File Matcher](Prozessoren/file-matcher.md)
- [Alt/Neu Matcher](Prozessoren/alt-neu-matcher.md)
- [XTF Metadaten-Extraktor](Prozessoren/xtf-metadaten.md)
- [XTF Validierung](Prozessoren/xtf-validierung.md)
- [XTF Diff](Prozessoren/xtf-diff.md)
- [ZIP Paketierung](Prozessoren/zip-paketierung.md)
- [ZIP Unpacker](Prozessoren/zip-unpacker.md)
- [XTF Fehlervisualisierung](Prozessoren/xtf-fehlervisualisierung.md)
- [GPKG Schema-Import](Prozessoren/gpkg-schema-import.md)
- [GPKG Daten-Import](Prozessoren/gpkg-import.md)
- [GPKG Daten-Aktualisierung](Prozessoren/gpkg-update.md)
- [GPKG Export](Prozessoren/gpkg-export.md)
- [GPKG Metadaten-Extraktor](Prozessoren/gpkg-metadaten.md)
- [GPKG Validierung](Prozessoren/gpkg-validierung.md)
- [XTF Diff Visualisierung](Prozessoren/xtf-diff-visualisierung.md)
