# Kafka

Schreibt pro [Lieferung](../../../GLOSSARY.md#lieferung) eine Nachricht in ein Topic von Apache Kafka, aus dem beliebige Systeme lesen. Die Nachricht trägt alles, was geopilot über die Lieferung weiss, ausser dem Inhalt der Dateien: Sie nennt jede Datei mit Grösse, Hash und Pfad zum Download, und ein [Bezüger](../../../GLOSSARY.md#bezüger) des Mandats holt sie bei geopilot. Setzt ein [Reaktions-Satz](../../../GLOSSARY.md#reaktions-satz) den Kanal als [Weitergabe](../../../GLOSSARY.md#weitergabe) ein (`transfers`), läuft er, sobald die Lieferung abgeschlossen ist, und bestimmt mit, ob sie als weitergegeben gilt. Als [Benachrichtigung](../../../GLOSSARY.md#benachrichtigung) (`notifications`) läuft er erst danach.

Der Kanal ist ein Proof of Concept auf dem Branch `kafka-delivery-channel`. Ins main kommt er, wenn ein Kunde seine Queue mitbringt.

## Implementierung

Ein Kafka-Kanal muss unter `channels[X].implementation` den Wert `Geopilot.Pipeline.Channels.Kafka.KafkaChannel` definieren.

## Konfiguration

| Parameter | Herkunft | Bedeutung |
| --- | --- | --- |
| `bootstrapServers` | Basis-Konfiguration, unter `Pipeline:ChannelConfigs` | Die Broker, bei denen der Kanal anfängt, als `host:port`, mehrere mit Komma getrennt. |
| `encryption` | Basis-Konfiguration, optional | `Tls` (Vorgabe) oder `None`. Ohne Verschlüsselung verbindet sich der Kanal nur ohne Anmeldung, etwa mit einem Broker im eigenen Netz. |
| `caLocation` | Basis-Konfiguration, optional | Eine PEM-Datei mit den Zertifikaten, denen der Kanal statt dem Zertifikatsspeicher des Systems vertraut, etwa denen einer internen CA. Nur mit Verschlüsselung. |
| `username`, `password` | Basis-Konfiguration, optional | Die Anmeldung mit SASL. Fehlen beide, verbindet sich der Kanal ohne Anmeldung. |
| `mechanism` | Basis-Konfiguration, mit Anmeldung Pflicht | `Plain`, `ScramSha256` oder `ScramSha512`. |
| `topic` | [Pipeline-Definition](../../../GLOSSARY.md#pipeline) (`default_config`, in einer [Reaktion](../../../GLOSSARY.md#reaktion) überschreibbar) oder Mandat (`mandate_config`) | Das Topic der Nachrichten. Es muss bestehen, der Kanal legt keines an. |

Die Werte der Basis-Konfiguration setzt nur der Betrieb: Setzt die Pipeline-Definition einen davon, startet geopilot nicht. Broker und Benutzer stehen in den Appsettings:

```json
"Pipeline": {
  "ChannelConfigs": {
    "Geopilot.Pipeline.Channels.Kafka.KafkaChannel": {
      "bootstrapServers": "kafka-1.example.ch:9093,kafka-2.example.ch:9093",
      "username": "geopilot",
      "mechanism": "ScramSha512"
    }
  }
}
```

Das Passwort gehört nicht in die Appsettings, sondern in eine Umgebungsvariable oder einen Vault:

```
Pipeline__ChannelConfigs__Geopilot.Pipeline.Channels.Kafka.KafkaChannel__password=...
```

Der Kanal kennzeichnet das Passwort als geheim (`[SecretConfigValue]`): Es kommt nur aus der Basis-Konfiguration, und das Ausführungsprotokoll, das zu jedem [Zustellversuch](../../../GLOSSARY.md#zustellversuch) die Konfiguration des Kanals festhält, zeigt es nur als `**********`.

Das Topic legt hier die Pipeline-Definition für alle Mandate mit diesem Reaktions-Satz fest:

```yaml
channels:
  - id: kafka
    implementation: Geopilot.Pipeline.Channels.Kafka.KafkaChannel
    default_config:
      topic: geopilot.deliveries
reaction_sets:
  - id: kafka
    display_name:
      de: Nachricht an Kafka
    transfers:
      - id: kafka
        display_name:
          de: Nachricht ins Topic geopilot.deliveries
        channel_id: kafka
```

## Nachricht

Pro Lieferung schreibt der Kanal eine Nachricht. Ihr Key ist die Id der Lieferung als Text, ihr Value JSON in UTF-8:

```json
{
  "deliveryId": 42,
  "deliveryKey": "aab2d3f323e338973ac2d561d34740ecd09c37d0e543a0cb05c2f645bccb1fd6",
  "deliveredAt": "2026-11-28T10:00:00+00:00",
  "mandate": { "id": 7, "key": "nutzungsplanung", "name": { "de": "Nutzungsplanung", "fr": "Plan d'affectation" } },
  "supplier": { "kind": "user", "name": "Erika Muster" },
  "partial": false,
  "precursorDeliveryId": 41,
  "comment": "Nachlieferung Ortsteil Rohr",
  "metadata": [
    { "title": { "de": "Gemeinde" }, "texts": ["Aarau"] },
    { "title": { "de": "Nutzung" }, "option": { "de": "Wohnzone" } },
    { "title": { "de": "Fläche" }, "number": 12.5 },
    { "title": { "de": "Stichtag" }, "date": "2026-11-27" }
  ],
  "files": [
    { "name": "Nutzungsplanung.xtf", "size": 48213, "sha256": "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", "downloadPath": "api/v1/delivery/assets/108" }
  ],
  "stacItemPath": "api/stac/collections/coll_7/items/item_42"
}
```

| Feld | Inhalt |
| --- | --- |
| `deliveryId` | Die Id der Lieferung, zugleich der Key der Nachricht. |
| `deliveryKey` | Der Schlüssel der Lieferung: der SHA-256-Hash ihrer Verarbeitungs-ID in der üblichen Schreibweise (Kleinbuchstaben mit Bindestrichen), hexadezimal in Kleinbuchstaben, wie in der Message-ID des [Mail-Kanals](mail.md). Ein Client, der die Lieferung selbst gestartet hat, bildet ihn aus seiner Verarbeitungs-ID und findet seine Nachricht damit. |
| `deliveredAt` | Wann die Lieferung erstellt wurde, in UTC. |
| `mandate` | Id, Name in den gepflegten Sprachen und, falls vorhanden, der Schlüssel, unter dem Maschinen-Clients das Mandat ansprechen (`key`). |
| `supplier` | Wer geliefert hat: `kind` ist `user` oder `machineClient`, dazu der Name. |
| `partial` | Ob der Lieferant die Lieferung als Teillieferung markiert hat. Fehlt, wenn das Mandat nicht danach fragt. |
| `precursorDeliveryId` | Die Id der Lieferung, der diese folgt. Fehlt, wenn der Lieferant keine genannt hat. |
| `comment` | Der Kommentar des Lieferanten. Fehlt, wenn er keinen geschrieben hat. |
| `metadata` | Die ausgefüllten Metadaten in der Reihenfolge des Mandats, je mit dem Titel und genau einem Wert: `texts` für einen Text oder eine Textliste, `option` für die gewählte Option, `number` für eine Zahl oder `date` für ein Datum. Leer gelassene Felder fehlen, die Liste kann leer sein. |
| `files` | Die Dateien der Lieferung, je mit dem Namen (`name`), der Grösse in Bytes (`size`), dem SHA-256-Hash in Hex (`sha256`) und dem Pfad zum Download, relativ zur Adresse von geopilot (`downloadPath`), siehe [Dateien](#dateien). |
| `stacItemPath` | Der Pfad der Lieferung in der STAC API, relativ zur Adresse von geopilot, siehe [Link](#link). |

Mehrsprachige Texte stehen als Objekt mit einem Eintrag pro Sprache. Ein Wert, der nicht gesetzt ist, fehlt. Neue Felder können dazukommen, ein Leser übergeht, was er nicht kennt.

### Dateien

`downloadPath` führt zum Download einer Datei, angehängt an die Adresse von geopilot, etwa `https://geopilot.example.ch/api/v1/delivery/assets/108`. Laden darf ein [Bezüger](../../../GLOSSARY.md#bezüger), ein Maschinen-Client, den ein Admin am Mandat eingetragen hat. Er meldet sich mit seinem Token an und lädt, sobald die Lieferung abgeschlossen ist, auch wenn andere Weitergaben noch laufen oder gescheitert sind. Ein Admin, und bei einem öffentlichen Mandat jeder, lädt erst, wenn die Lieferung weitergegeben ist, wie beim [STAC-Item](#link). Mit `size` und `sha256` prüft der Leser, ob er die Datei vollständig hat.

Die Bezüger eines Mandats setzt ein Admin im Formular des Mandats, neben den Organisationen. In der API gehören sie wie die Organisationen zum Mandat (`consumers`). Maschinen-Clients gibt es nur mit maschineller Lieferung (`MachineDelivery:Enabled`); ohne sie fehlt das Feld, und Bezüger laden nichts.

### Link

`stacItemPath` führt zum STAC-Item der Lieferung, angehängt an die Adresse von geopilot, etwa `https://geopilot.example.ch/api/stac/collections/coll_7/items/item_42`. Das Item nennt die Dateien mit ihren Download-Links. Zwei Einschränkungen:

- Das Item antwortet erst, wenn die Lieferung weitergegeben ist. Als Weitergabe geht die Nachricht hinaus, bevor das der Fall ist: Wer sofort nachschlägt, bekommt kurz ein 404. Hängt eine andere Weitergabe desselben Reaktions-Satzes, bleibt es dabei, bis auch sie gelingt. Als Benachrichtigung kommt die Nachricht erst, wenn das Item antwortet.
- Ohne Anmeldung zeigt der STAC-Katalog nur Lieferungen öffentlicher Mandate, und dort ohne Lieferant, Kommentar und Metadaten. Alles andere sieht nur ein Admin.

## Ablauf

- Ein Versuch gelingt, sobald alle Replikas des Topics die Nachricht haben (`acks=all`). Bestätigt der Broker nicht innert 30 Sekunden, scheitert der Versuch mit dem Grund von Kafka und wird wiederholt wie jeder andere.
- Ein Topic, das es nicht gibt, lässt den Versuch scheitern, auch wenn der Broker Topics selbst anlegen würde. Ein Tippfehler fällt so auf, statt still ein neues Topic anzulegen.
- Eine falsche Anmeldung lässt den Versuch ebenso scheitern. Kafka wiederholt die Anmeldung, bis die 30 Sekunden um sind. Die Meldung nennt dann Topic, Broker, den Grund von Kafka und den letzten Fehler der Verbindung, etwa `Invalid username or password`, nie das Passwort.
- Was die Kafka-Bibliothek (librdkafka) während eines Versuchs meldet, steht im Log, etwa eine abgewiesene Anmeldung oder einen Broker, der nicht antwortet. Die Zeilen beginnen nach dem Versuch mit `librdkafka`. Scheitert die Verbindung, wiederholt die Bibliothek ihre Meldung bei jedem neuen Verbindungsaufbau, bis mehrmals pro Sekunde, solange der Versuch läuft. Was sie als Fehler meldet, steht mit der Stufe Warning im Log: Ob der Versuch gescheitert ist, meldet geopilot selbst. Ohne Störung meldet die Bibliothek nichts.
- Eine Reihenfolge der Nachrichten sichert der Kanal nicht zu. Der Key ist die `deliveryId`: In einem Topic mit mehreren Partitionen verteilen sich die Lieferungen eines Mandats auf alle, und ein wiederholter Versuch schreibt seine Nachricht nach jüngeren. Wann eine Lieferung erstellt wurde, sagt `deliveredAt`.
- Scheitert ein Versuch, nachdem der Broker die Nachricht schon angenommen hat, schreibt der nächste sie noch einmal. Ein Leser erkennt die Wiederholung an der `deliveryId`.
- Der Kanal liest den Inhalt keiner Datei der Lieferung.

## Personendaten

Die Nachricht trägt den Namen des Lieferanten, bei einer maschinellen [Lieferung](../../../GLOSSARY.md#lieferung) den des Clients, dazu seinen Kommentar und die Metadaten. Jeder, der das Topic lesen darf, sieht sie, solange Kafka die Nachricht hält. Im STAC-Katalog sieht diese Angaben nur ein Admin. Mail-Adressen und die [verantwortlichen Personen](../../../GLOSSARY.md#verantwortliche-person) eines Clients kommen nicht in die Nachricht. Wer das Topic einrichtet, legt mit den Leserechten und der Retention fest, wie weit diese Angaben reichen.

## Betrieb

- geopilot startet nicht, wenn der [Kanal](../../../GLOSSARY.md#kanal) seine Konfiguration abweist: keine Broker, kein Topic, ein Benutzername ohne Passwort oder umgekehrt, eine Anmeldung ohne Mechanismus oder ohne Verschlüsselung, ein Mechanismus ohne Anmeldung, oder eine CA-Datei ohne Verschlüsselung oder an einem Pfad, an dem keine Datei liegt. Ein leeres Topic an einem Mandat lehnt das Speichern des Mandats ab.
- Das Zertifikat des Brokers wird immer geprüft: gegen den Zertifikatsspeicher des Systems oder, mit `caLocation`, gegen die Zertifikate dieser Datei. Für einen Broker mit dem Zertifikat einer internen CA reicht so eine gemountete Datei, ein eigenes Image braucht es nicht.
- Angemeldet wird nur mit Benutzername und Passwort (SASL), nicht mit Client-Zertifikat, OAuth oder AWS IAM.
- Der Kanal schreibt idempotent (`enable.idempotence`). Ältere Broker mit ACLs verlangen dafür vom Benutzer zusätzlich das Recht `IdempotentWrite` auf dem Cluster; fehlt es, scheitert jeder Versuch an der Berechtigung.
- Jeder Versuch baut eine eigene Verbindung zum Broker auf. Bei vielen Lieferungen bräuchte es einen Producer, den sich die Versuche teilen.

## Lokal

`docker compose --profile kafka up -d` startet drei Dienste, die ohne das Profil nicht laufen:

- `kafka` nimmt Verbindungen ohne Verschlüsselung und Anmeldung auf `localhost:9092` an und mit SASL PLAIN über TLS und dem Dev-Zertifikat auf `localhost:9093`, mit Benutzer und Passwort `geopilot`. Dienste im Compose erreichen ihn unter `kafka:19092`.
- `kafka-init` legt das Topic `geopilot.deliveries` an, in das der Reaktions-Satz `kafka` aus `basicPipeline_02.yaml` schreibt.
- `kafka-ui` zeigt Topics und Nachrichten unter http://localhost:8090 und kann Testnachrichten schreiben.

Auch die Integrationstests des Kanals (`KafkaChannelIntegrationTest`) brauchen diesen Broker. Ohne ihn scheitern sie schon beim Anlegen ihres Topics.

`appsettings.Development.json` spricht `localhost:9092` an und schliesst das Löschfenster nach zwei Minuten. Für den Weg mit Anmeldung gehört in `appsettings.Local.json`:

```json
"Pipeline": {
  "ChannelConfigs": {
    "Geopilot.Pipeline.Channels.Kafka.KafkaChannel": {
      "bootstrapServers": "localhost:9093",
      "encryption": "Tls",
      "caLocation": "../../certs/cert.pem",
      "username": "geopilot",
      "password": "geopilot",
      "mechanism": "Plain"
    }
  }
}
```

Unter Windows vertraut librdkafka dem Dev-Zertifikat aus dem Zertifikatsspeicher nicht, obwohl es dort steht. Deshalb nennt das Overlay die Datei selbst, relativ zum Arbeitsverzeichnis der API (aus Visual Studio `src/Geopilot.Api`).

Für eine Demo wählt ein Admin beim Mandat den Reaktions-Satz «Nachricht an Kafka», am besten bei einem öffentlichen Mandat, damit der Link ohne Anmeldung aufgeht. Zwei Minuten nach einer Lieferung auf dieses Mandat steht die Nachricht im Topic. Damit ein Client die Dateien holt, trägt ihn ein Admin im Formular des Mandats als Bezüger ein; er lädt dann mit seinem Token über `downloadPath`. Den Unterschied zeigt ein Mandat, das seine Lieferungen nur Admins zeigt: Dort lädt ohne Token niemand.
