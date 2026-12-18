# Maschinelle Lieferung

Datenlieferantinnen und -lieferanten, die ihre Daten aus einem automatisierten Prozess abgeben, brauchen keine Weboberfläche. geopilot bietet ihnen dafür eine eigene Ressource: ein Aufruf übergibt Mandat, Lieferangaben und Daten, danach wird der [Versuch](../GLOSSARY.md#versuch) abgefragt, bis er geliefert oder abgelehnt ist. Die [Lieferung](../GLOSSARY.md#lieferung) erstellt geopilot selbst, sobald der Lauf sie zulässt.

Diese Schnittstelle ist bewusst von der Weboberfläche getrennt. Die Endpunkte, die das Frontend bedient, bewegen sich mit ihm; die hier beschriebenen sollen über die Zeit stabil bleiben.

Maschinell und über die Weboberfläche gelieferte Daten landen in derselben Ablage: dieselbe [Pipeline](../GLOSSARY.md#pipeline), dieselbe `Delivery` mit ihren `Assets`, dasselbe Protokoll (siehe [Ausführungsprotokoll](Ausfuehrungsprotokoll.md)).

## Voraussetzungen

- **Die Installation bietet die Fähigkeit an.** Ohne `MachineDelivery:Enabled` existieren die Endpunkte nicht: sie sind weder erreichbar noch in der OpenAPI-Beschreibung sichtbar.
- **Das Mandat trägt einen Schlüssel.** Der Client spricht ein Mandat über diesen Schlüssel an, nicht über seine Datenbank-Id. Administratorinnen und Administratoren vergeben ihn in der Mandatsverwaltung; er ist installationsweit eindeutig.
- **Der Aufrufer ist authentifiziert und darf auf das Mandat.** Ein Maschinen-Client ist in geopilot registriert und einer oder mehreren Organisationen zugeteilt (siehe [Authentifizierung](#authentifizierung)). Liefern darf der Aufrufer auf ein Mandat, wenn er einer Organisation angehört, der es zugeteilt ist. Dass ein Mandat öffentlich ist, genügt nicht: das gibt es allen zum Prüfen frei, nicht zum Liefern. Anonyme maschinelle [Lieferungen](../GLOSSARY.md#lieferung) gibt es nicht: eine Lieferung hat immer einen Lieferanten.

## Authentifizierung

Ein Maschinen-Client holt sich sein Token mit **Client Credentials** (Client ID und Secret) beim Identity Provider der Installation, demselben, an dem sich auch die Benutzerinnen und Benutzer anmelden: dieselbe Authority, dieselbe Audience. Je nach Identity Provider trägt das Token die Audience erst, wenn der Client sie beim Token-Aufruf über einen Scope anfordert; die Referenzskripte unter `scripts/` nehmen diesen Scope mit `-Scope`. Verlangt die Installation [Pflicht-Claims](../README.md#pflicht-claims) (`Auth:RequiredClaims`), muss das Token des Maschinen-Clients diese Claims ebenfalls enthalten. Je nach Identity Provider liefert das Token diese Claims erst mit einem passenden Scope, bei ZITADEL zum Beispiel `urn:zitadel:iam:user:resourceowner`. Das Token schickt er unverändert als `Authorization: Bearer <token>` mit.

Die Zugangsdaten verwaltet der Identity Provider. geopilot kennt einen Client über seine **Kennung**, das `sub` seines Tokens. Bei opaken Tokens ist es das `sub` der Introspection-Antwort, ersatzweise deren `client_id`. Eine Administratorin oder ein Administrator registriert den Client in der Verwaltung unter *Maschinen-Clients* mit dieser Kennung und einem Anzeigenamen und teilt ihn Organisationen zu, so wie eine Person; über die Organisationen erreicht der Client seine Mandate. Dazu kann sie ihm [verantwortliche Personen](../GLOSSARY.md#verantwortliche-person) zuordnen: Sie sehen seine [Lieferungen](../GLOSSARY.md#lieferung) unter *Meine Lieferungen*, dürfen sie im [Löschfenster](../GLOSSARY.md#löschfenster) löschen wie eigene und bekommen die Mail, die eine Lieferung mit `includeSupplier` an ihren Lieferanten schickt. Rechte auf die Mandate des Clients bekommen sie dadurch nicht. Nichts registriert einen Client von sich aus: ein gültiges Token mit unbekannter Kennung wird mit `403` abgewiesen, und das Log der Installation nennt die Kennung, damit sie beim Registrieren nicht am Identity Provider zusammengesucht werden muss. Ein deaktivierter Client wird ebenso abgewiesen, und auf den offenen Endpunkten der [Verarbeitung](../GLOSSARY.md#verarbeitung) zählt er ab dann als niemand, erreicht also auch die nicht öffentlichen Mandate seiner Organisationen nicht mehr. Das ist der Weg, einen Client zu sperren, ohne am Identity Provider etwas zu ändern.

Die Zugangsdaten eines Clients öffnen die Weboberfläche nicht. Ein Client ist kein Benutzer: er erreicht ausschliesslich `api/v1/submission*`, weder eine Lieferungsliste noch die Verwaltung, und ein Token, dessen Kennung als Client registriert ist, wird nirgends als Person behandelt, auch wenn der Identity Provider dazu Benutzerinformationen liefern würde; geopilot fragt sie für einen registrierten Client gar nicht ab. Umgekehrt lässt sich die Kennung einer bestehenden Person nicht als Client registrieren.

Der Anzeigename des Clients erscheint als Lieferant, im Portal wie im STAC-Katalog für Administratoren, und das [Protokoll](Ausfuehrungsprotokoll.md) hält den Client fest.

Ein Benutzer-Token wird auf diesen Endpunkten derzeit ebenfalls angenommen. Das dient Probe und Support und wird in einem späteren Schritt auf Clients eingeschränkt.

## Der Ablauf

Wie die Dateien hereinkommen, hängt davon ab, wo die Installation ihre Uploads ablegt. Das ist eine Betriebsentscheidung, keine des Clients, und der Server sagt in der Antwort, welche Form er erwartet.

| Ablage der Uploads | Route | Form |
| --- | --- | --- |
| ausserhalb der API (Objektspeicher) | `POST api/v1/submission` | JSON, verweist auf einen vorher erstellten Upload |
| durch die API (lokales Verzeichnis) | `POST api/v1/submission/multipart` | `multipart/form-data`, die Dateien liegen im Request |

Wer die falsche Route wählt, erhält `400` mit dem Hinweis auf die richtige. Ein Client wird einmal pro Installation eingerichtet und kennt danach seine Form, so wie er auch seinen Mandatsschlüssel kennt.

In beiden Formen gilt dieselbe Regel für Dateinamen. Ein Name darf keine Steuer- oder unsichtbaren Formatzeichen enthalten, keines der Zeichen `\ / : * ? " < > |` und kein `..`. Er darf nicht mit einem Leerzeichen beginnen oder enden und nicht mit einem Punkt enden. geopilot benennt einen solchen Namen nicht um, sondern weist ihn mit `400` ab. Bei der Variante mit vorherigem Upload geschieht das schon bei `POST api/v2/upload`.

Unter [`scripts/`](../scripts/README.md) liegen zwei PowerShell-Skripte, die je eine der beiden Formen von Anfang bis Ende fahren, vom Token bis zum Endstatus. Sie eignen sich als Startpunkt für einen eigenen Client.

### Variante mit vorherigem Upload

1. `POST api/v2/upload` meldet die Dateien mit Name und Grösse an und liefert je Datei eine Upload-URL (`uploadUrl`) mit den Headern für den Upload (`uploadHeaders`).
2. Der Client lädt jede Datei mit `PUT` an die zurückgegebene URL hoch und sendet dabei alle Header aus `uploadHeaders` mit. Welche Header der Object Storage verlangt, hängt vom Provider der Installation ab.
3. `POST api/v1/submission` startet den [Versuch](../GLOSSARY.md#versuch):

```json
{
  "mandateKey": "av-2026",
  "uploadId": "0f9c1f2e-4d3b-4a1e-9f2c-7b8e5d4a3c21",
  "clientReference": "LIEF-2026-0815",
  "comment": "Nachlieferung Perimeter Nord",
  "partialDelivery": false,
  "precursorDeliveryId": 42,
  "metadata": { "project_number": "2026-117", "responsible": "canton" }
}
```

`mandateKey` und `uploadId` sind Pflicht. Ob `comment`, `partialDelivery` und `precursorDeliveryId` verboten, erlaubt oder Pflicht sind, legt das Mandat fest.

`metadata` trägt die Werte der zusätzlichen Felder, die das Mandat vorsieht. Es ist ein Objekt mit der Id des Felds als Schlüssel. Das Wertformat hängt vom Typ des Felds ab: Text und Datum (`2026-11-04`) sind Strings, eine Textliste ist ein Array von Strings, eine Auswahl nennt die Id der gewählten Option, eine Ganzzahl und eine Dezimalzahl sind JSON-Zahlen. Eine Ganzzahl steht ohne Dezimalpunkt und ohne Exponent (`12`, nicht `12.0`). Als nicht ausgefüllt gilt ein fehlender Schlüssel, `null`, ein leerer oder nur aus Leerzeichen bestehender String und ein leeres Array oder eines aus lauter solchen Strings. Ob ein Feld Pflicht ist, legt das Mandat fest. Eine unbekannte Id weist geopilot ab. Fehler stehen im Feld `errors` der Antwort `400`, unter dem Schlüssel `metadata.<id>`.

Die Felder gehören damit zum Vertrag des Clients. Wird die Id eines Felds oder einer Option geändert, ein Feld oder eine Option entfernt, der Typ eines Felds geändert oder ein Feld zur Pflicht gemacht, bricht ein Client, der die Änderung nicht mitmacht. Geprüft wird immer gegen das Mandat im Moment der Prüfung, auch wenn geopilot die [Lieferung](../GLOSSARY.md#lieferung) eines bereits angenommenen Versuchs selbst erstellt. Erfüllen seine Werte die Felder, die das Mandat in diesem Moment hat, nicht mehr, wird die Lieferung abgewiesen: Der Versuch endet als `failed`, `messages` nennt die betroffenen Felder, und der Client muss einen neuen Versuch starten.

`clientReference` ist optional: die eigene Kennung des Clients für die Lieferung, etwa seine Lieferungsnummer. Der Client schickt bei jedem Versuch derselben Lieferung dieselbe Kennung mit, ob er nach `failed` dieselben Daten oder nach `rejected` korrigierte schickt. Vergeben muss sie der Client, weil ein gescheiterter Versuch oft gar keine Id von geopilot erhält, etwa bei `503` oder einem Timeout vor der Antwort. geopilot hält die Kennung im [Protokoll](Ausfuehrungsprotokoll.md) fest, gibt sie im Statusdokument zurück und fasst in der Übersicht der Protokolle die Versuche mit derselben Kennung, vom selben Lieferanten und für dasselbe Mandat zusammen. Leerzeichen und Zeilenumbrüche am Anfang und am Ende fallen weg, danach wird exakt verglichen, Gross- und Kleinschreibung eingeschlossen; eine Kennung nur aus solchen Zeichen gilt als keine. Die Kennung darf höchstens 128 Zeichen lang sein und keine Steuer- oder unsichtbaren Formatzeichen enthalten, die zwei gleich aussehende Kennungen zu zwei Lieferungen machen würden; sonst antwortet geopilot mit `400`. Darüber hinaus prüft geopilot sie nicht, auch nicht gegen frühere Versuche.

### Variante mit Dateien im Request

Ein Aufruf genügt. Die Formularfelder heissen wie die JSON-Felder oben, ohne `uploadId`. `metadata` ist dasselbe JSON-Objekt wie in der JSON-Route, als Text:

```bash
curl -X POST https://geopilot.example.ch/api/v1/submission/multipart \
  -H "Authorization: Bearer $TOKEN" \
  -F "mandateKey=av-2026" \
  -F "clientReference=LIEF-2026-0815" \
  -F "comment=Nachlieferung Perimeter Nord" \
  -F 'metadata={"project_number":"2026-117"}' \
  -F "file=@lieferung.xtf"
```

**Die Felder müssen vor den Dateien gesendet werden.** Daran hängt eine Zusage: geopilot prüft Mandat und Lieferangaben, bevor es den ersten Byte Dateiinhalt liest. Bei einem Tippfehler im Schlüssel bricht der Server ab, statt erst eine mehrere Gigabyte grosse Datei entgegenzunehmen. Übliche HTTP-Clients senden die Teile in der Reihenfolge, in der sie angegeben werden. Der Feldname der Dateien spielt keine Rolle, entscheidend ist, dass der Teil einen Dateinamen trägt, der die Regel für Dateinamen einhält. Die OpenAPI-Beschreibung der Installation (`/swagger/all/swagger.json`) führt diese Form als `multipart/form-data`-Body der Route, mit denselben Feldern und den Dateien.

Ein einzelnes Formularfeld darf 8 KB gross sein. Das betrifft in der Praxis nur `comment` und `metadata`; ein längeres Feld wird mit `400` abgewiesen. Ebenso ein Feld `metadata`, dessen Text sich nicht als JSON-Objekt lesen lässt, mit dem Fehler unter dem Schlüssel `metadata`.

### Antwort

Beide Routen antworten mit `202 Accepted`, einem `Location` auf den Statusendpunkt und dem Statusdokument. Die Id des Versuchs ist zugleich die Id seiner [Verarbeitung](../GLOSSARY.md#verarbeitung). Lässt sich die Verarbeitung wegen eines [technischen Fehlers](../GLOSSARY.md#technischer-fehler) nicht starten, meldet schon dieses Statusdokument `failed`, mit demselben Inhalt wie danach die Statusabfrage.

## Status abfragen

`GET api/v1/submission/{id}`

```json
{
  "id": "3f7a2b91-8c4d-4e5f-a1b2-c3d4e5f60718",
  "state": "rejected",
  "mandateKey": "av-2026",
  "clientReference": "LIEF-2026-0815",
  "deliveryId": null,
  "messages": [
    {
      "step": "validation",
      "severity": "warning",
      "text": { "de": "Die Validierung war nicht erfolgreich.", "en": "The validation was not successful." }
    }
  ],
  "downloads": [
    {
      "step": "validation",
      "name": "validation.log",
      "url": "https://geopilot.example.ch/api/v1/submission/3f7a2b91-.../downloads/validation_validation.log"
    }
  ]
}
```

`state` trägt das Ergebnis, und zwar als einziges Feld:

| `state` | Bedeutung |
| --- | --- |
| `processing` | Der Lauf ist unterwegs, oder er ist fertig und die [Lieferung](../GLOSSARY.md#lieferung) noch nicht erstellt. |
| `delivered` | Die [Pipeline](../GLOSSARY.md#pipeline) hat die Daten angenommen, die Lieferung existiert. `deliveryId` ist gesetzt. |
| `rejected` | Die Pipeline hat die Daten geprüft und abgelehnt. Es entsteht keine Lieferung, und die Daten müssen korrigiert werden. |
| `failed` | So weit kam es nicht, oder die Lieferung liess sich nicht erstellen. Nicht die Daten sind das Problem, der [Versuch](../GLOSSARY.md#versuch) kann wiederholt werden. |

Damit ist auch die Frage beantwortet, ob die Prüfungen bestanden wurden: `delivered` heisst ja, `rejected` heisst nein. Ein eigenes Feld dafür gibt es bewusst nicht. geopilot kennt keinen ausgezeichneten Validierungsschritt; was eine Pipeline prüft und welcher Prozessor ablehnt, steht in ihrer Definition, und eine Pipeline muss überhaupt nichts prüfen. `rejected` sagt deshalb genau so viel, wie sich ehrlich sagen lässt: diese Pipeline hat diese Daten nicht angenommen.

Der Unterschied zwischen `rejected` und `failed` ist der, auf den ein Client reagiert. `rejected` heisst korrigieren, `failed` heisst wiederholen. Auch der Fall, dass die Daten in Ordnung waren und nur das Erstellen der Lieferung scheiterte, ist deshalb `failed`: zu korrigieren gibt es nichts, und `messages` nennt den Grund.

Ein fertiger Lauf bleibt kurz auf `processing`, bis die Lieferung erstellt ist. `delivered` ohne `deliveryId` gibt es nicht. Wird die Lieferung nach einem `failed` doch noch erstellt, etwa von Hand über `POST api/v1/delivery`, meldet der Versuch danach `delivered` mit deren `deliveryId`.

`messages` sammelt, was die Schritte gemeldet haben, je mit Schritt und Gewicht (`info`, `warning`, `error`). Die Texte sind mehrsprachig, wie überall in geopilot. Scheitert ein Schritt ohne Meldung einer Bedingung, steht dort sein [Fehlerhinweis](../GLOSSARY.md#fehlerhinweis) mit `error`: ein fester Text mit der Id des Versuchs als Referenz für den Support. Scheitert die Verarbeitung nicht an einem Schritt, sondern an einem technischen Fehler, an der Zeitüberschreitung oder am Herunterfahren von geopilot, steht nach den Meldungen der Schritte ihr Fehlerhinweis mit `step` `processing` und `error`. Das gilt auch, wenn die Instanz ausfällt, die den Versuch ausführt: Dann sagt der Fehlerhinweis, dass die Verarbeitung unterbrochen wurde und ihr Ergebnis unbekannt ist (siehe [Lebensdauer](#lebensdauer)). Für jeden Fehlerhinweis gilt: Endet auch der nächste Versuch mit `failed`, wendet sich der Client mit dieser Id an den Support.

`clientReference` ist die Kennung der Lieferung, die der Versuch trug, oder `null`, wenn er keine trug.

## Was der Lauf zum Herunterladen anbietet

Alles, was ein Schritt über die Ausgabeaktion `Download` bereitstellt, steht in `downloads`, je mit dem Schritt, der es erzeugt hat. Was das ist, entscheidet die [Pipeline-Definition](../GLOSSARY.md#pipeline): bei der mitgelieferten XTF-Validierung ist es das Validierungsprotokoll, eine andere Pipeline kann dort einen Bericht oder umgewandelte Daten anbieten. geopilot weiss nur, dass die Datei zum Herunterladen markiert wurde.

**Der Client wählt über `step` und `name` aus und holt die Datei über `url`.** Die URL ist der einzige zugesicherte Weg. Sie aus `name` zusammenzusetzen geht schief: `name` ist der Name, den der Schritt der Datei gegeben hat, und weil zwei Schritte denselben Namen vergeben dürfen, steht in der URL ein davon abgeleiteter, eindeutiger Ablagename. Im Beispiel oben heisst die Datei `validation.log` und liegt unter `validation_validation.log`. Heruntergeladen wird sie wieder als `validation.log`.

## Lebensdauer

Ein [Versuch](../GLOSSARY.md#versuch) steht in der Datenbank, im [Protokoll](Ausfuehrungsprotokoll.md) seiner [Verarbeitung](../GLOSSARY.md#verarbeitung). Abfragbar ist er, solange seine Verarbeitung läuft, und danach während `Processing:JobRetention` ab dem Ende des Laufs (standardmässig ein Tag), auf jeder Instanz und auch nach einem Neustart der Applikation. Danach antwortet der Statusendpunkt mit `404`. Fällt die Instanz aus, die den Versuch ausführt, meldet er drei Minuten nach ihrem letzten Heartbeat `failed`: Die Verarbeitung ist dann [tot](../GLOSSARY.md#tote-verarbeitung) und ihr Ergebnis unbekannt (siehe [Lebendigkeit](Ausfuehrungsprotokoll.md#lebendigkeit)). Das gilt auch, wenn die Instanz nach einem lieferbaren Lauf ausfällt, bevor sie die Lieferung erstellt hat; dann nennt eine Meldung mit `step` `delivery` den Grund. Abfragbar bleibt ein solcher Versuch während `Processing:JobRetention` ab dem letzten Heartbeat, und der Client wiederholt ihn wie nach jedem `failed`.

**Der dauerhafte Griff ist die `deliveryId`.** Die [Lieferung](../GLOSSARY.md#lieferung) ist eine echte Entität, sie überlebt Neustarts und Aufräumläufe. Ein Client, der die Antwort verloren hat, klärt den Ausgang nicht selbst: eine Lieferungsliste gibt es für Clients nicht. In der Weboberfläche sieht die Lieferung, wer die Administration bedient, und unter *Meine Lieferungen* jede für den Client [verantwortliche Person](../GLOSSARY.md#verantwortliche-person); einer Person der zuständigen Organisation zeigt sie `GET api/v1/delivery/summary?mandateId=`.

Die Links in `downloads` haben ein **kürzeres** Fenster als der Versuch selbst: Downloads werden `Processing:DownloadRetention` nach dem Ende des Laufs aufgeräumt, standardmässig nach einer Stunde, während die Verarbeitung einen Tag bleibt. Ein Client, der langsam abfragt, kann also einen fertigen Lauf vorfinden, dessen Dateien schon weg sind. Wer maschinelle Lieferungen anbietet, sollte `DownloadRetention` an die erwartete Abfragefrequenz anpassen.

## Antworten

| Code | Wann |
| --- | --- |
| `202` | Der [Versuch](../GLOSSARY.md#versuch) ist angenommen und läuft. |
| `400` | Die Anfrage hat die falsche Form für diese Installation, das Mandat nimmt die Dateitypen nicht (oder der Upload enthält keine Datei mit Dateiendung, an der sie sich prüfen liessen), ein Dateiname verletzt die Regel für Dateinamen, die `clientReference` ist zu lang oder enthält Steuer- oder unsichtbare Formatzeichen, oder die Lieferangaben verletzen die Regeln des Mandats (die beiden letzten als `ValidationProblemDetails` je Feld). |
| `401` | Kein oder kein gültiges Token. |
| `403` | Das Token gehört weder einem registrierten, aktiven Maschinen-Client noch einem aktiven Benutzer. Das Log der Installation nennt die Kennung, die zu registrieren wäre. |
| `404` | Kein Mandat mit diesem Schlüssel ist für den Aufrufer erreichbar, der Upload ist unbekannt, oder der Versuch ist unbekannt oder seine [Lebensdauer](#lebensdauer) abgelaufen. |
| `409` | Das Mandat nimmt keine [Lieferungen](../GLOSSARY.md#lieferung) an, es nennt keine [Pipeline](../GLOSSARY.md#pipeline), die diese Installation anbietet, oder ein früherer Versuch verarbeitet denselben Upload noch. |
| `413` | Eine Datei ist grösser, als die Installation annimmt. |
| `503` | Die Installation hält bereits so viele oder so grosse Uploads, wie sie gleichzeitig annimmt. `Retry-After` nennt die Wartezeit in Sekunden. |

`400`, `409` und `413` heissen "korrigiere die Anfrage", `503` heisst "schicke dieselbe Anfrage später nochmals". Ein Client, der beides gleich behandelt, wiederholt entweder vergeblich oder gibt zu früh auf. Verarbeitet ein früherer Versuch den Upload noch, fragt der Client diesen Versuch ab, statt den Upload ein zweites Mal zu schicken.

Ein unbekannter Schlüssel und ein nicht erreichbares Mandat ergeben **dieselbe** Antwort. Sonst wäre der Endpunkt ein Verzeichnis fremder Mandatsschlüssel.

Der Schlüsselvergleich ist **exakt, auch in der Gross- und Kleinschreibung**. `AV-2026` und `av-2026` sind verschiedene Schlüssel, und nur einer davon existiert. Leerzeichen und Zeilenumbrüche am Anfang und Ende werden entfernt, wie beim Speichern des Schlüssels: ein Wert aus einer Konfigurationsdatei verfehlt sein Mandat nicht wegen eines Zeilenumbruchs.

## Hinweis für Pipeline-Definitionen

Ob ungültige Daten beim Client als `rejected` oder als `failed` ankommen, entscheidet die [Pipeline-Definition](../GLOSSARY.md#pipeline), nicht geopilot.

- Eine Definition, die die [Lieferung](../GLOSSARY.md#lieferung) über `restrict_delivery_conditions` sperrt, führt zu `rejected`. Das ist die richtige Aussage: geprüft und nicht angenommen, der Client korrigiert seine Daten.
- Eine Definition, die denselben Sachverhalt über `fail_conditions` abbildet, führt zu `failed`. Der Client liest daraus "wiederhole es", obwohl seine Daten das Problem sind, und ein Serverproblem ist davon nicht mehr zu unterscheiden.

Für Mandate, die maschinell bedient werden, gehören datenbedingte Ablehnungen deshalb in `restrict_delivery_conditions` (siehe [Pipelines](pipeline/Pipelines.md)).

Eine Bedingung aus `fail_conditions` braucht eine `message`. Ohne sie sieht der Client in `messages` nur den festen [Fehlerhinweis](../GLOSSARY.md#fehlerhinweis) mit der Referenz für den Support, nicht den Grund.

Ein Maschinen-Client beantwortet keine [Starteingabe](../GLOSSARY.md#starteingabe), seine Verarbeitung läuft ohne Antworten. Eine Pipeline für ein Mandat, das maschinell bedient wird, muss ohne sie auskommen, etwa mit einer Condition `[start_input.id] == null`, die den lesenden Schritt überspringt (siehe [Starteingaben](pipeline/Pipelines.md#starteingaben)). Braucht ein Schritt die Datei, scheitert er, und der Versuch endet als `failed`.

## Wenn die Fähigkeit nicht eingeschaltet ist

Ohne `MachineDelivery:Enabled` werden die Endpunkte gar nicht erst eingerichtet. Sie antworten nicht, und sie stehen nicht in der OpenAPI-Beschreibung der Installation. Ein Aufruf bekommt dann, was diese Installation auf einen unbekannten Pfad antwortet, und das ist kein verlässliches `404`: mit gültigem Token ist es `403`. Ob eine Installation maschinelle [Lieferungen](../GLOSSARY.md#lieferung) anbietet, ist eine Betriebsentscheidung und nichts, was ein Client zur Laufzeit aushandelt. Die Antwort auf die Frage steht in der OpenAPI-Beschreibung. Auch das Schlüsselfeld am Mandat wird in der Verwaltung dann nicht angeboten, und ein mitgeschickter Schlüssel wird ignoriert, ohne einen bereits gespeicherten zu überschreiben. Dasselbe gilt für die Maschinen-Clients: ihre Verwaltung (`api/v1/machineclient` und die Seite *Maschinen-Clients*) existiert nicht, und eine Organisation behält ihre zugeteilten Clients, auch wenn sie ohne die Fähigkeit gespeichert wird. So pflegt niemand einen Wert, der für seine Installation keine Bedeutung hat.
