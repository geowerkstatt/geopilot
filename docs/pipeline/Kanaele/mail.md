# Mail

Schickt eine Mail über eine [Lieferung](../../../GLOSSARY.md#lieferung), etwa an die Stelle, welche sie übernimmt. Setzt ein [Reaktions-Satz](../../../GLOSSARY.md#reaktions-satz) den Mail-Kanal als [Benachrichtigung](../../../GLOSSARY.md#benachrichtigung) ein (`notifications`), läuft er, sobald die Lieferung weitergegeben ist, und ändert ihren Zustand nie. Mit dem Schalter `includeSupplier` geht dieselbe Mail auch an den Lieferanten, bei einer maschinellen Lieferung an die Personen, die für den Client verantwortlich sind, und ist damit seine Quittung. Wer dem Lieferanten eine eigene Mail schicken will, nimmt eine zweite Benachrichtigung mit einem anderen Template, die nur den Schalter setzt.

## Implementierung

Ein Mail-Kanal muss unter `channels[X].implementation` den Wert `Geopilot.Pipeline.Channels.Mail.MailChannel` definieren.

## Konfiguration

| Parameter | Herkunft | Bedeutung |
| --- | --- | --- |
| `host` | Basis-Konfiguration, unter `Pipeline:ChannelConfigs` | Der Mailserver. |
| `port` | Basis-Konfiguration | Der Port des Mailservers, meist 587 mit STARTTLS und 465 mit TLS von Anfang an. |
| `sender` | Basis-Konfiguration | Die Absenderadresse. Mit ihrer Domain stellt sich der [Kanal](../../../GLOSSARY.md#kanal) dem Server vor. |
| `username`, `password` | Basis-Konfiguration, optional | Die Anmeldung am Server. Fehlen beide, sendet der Kanal ohne Anmeldung. |
| `encryption` | Basis-Konfiguration, optional | `StartTls` (Vorgabe), `SslOnConnect` oder `None`. Ohne Verschlüsselung sendet der Kanal nur ohne Anmeldung, etwa an einen Relay im eigenen Netz. |
| `template` | [Pipeline-Definition](../../../GLOSSARY.md#pipeline) (`default_config`, in einer [Reaktion](../../../GLOSSARY.md#reaktion) überschreibbar) | Der Pfad des Templates relativ zum Ressourcen-Verzeichnis (`Storage:ResourcesDirectory`), siehe [Template](#template). |
| `to`, `cc`, `bcc` | Pipeline-Definition oder Mandat (`mandate_config`), optional | Listen von Mail-Adressen für `To`, `Cc` und `Bcc`. |
| `includeSupplier` | Pipeline-Definition oder Mandat (`mandate_config`), optional | Ob der Lieferant ebenfalls ins `To` kommt, bei einer maschinellen [Lieferung](../../../GLOSSARY.md#lieferung) die für den Client [verantwortlichen Personen](../../../GLOSSARY.md#verantwortliche-person). Nicht gesetzt heisst nein. |

Die Werte der Basis-Konfiguration setzt nur der Betrieb: Setzt die Pipeline-Definition einen davon, startet geopilot nicht. Server und Absender stehen in den Appsettings:

```json
"Pipeline": {
  "ChannelConfigs": {
    "Geopilot.Pipeline.Channels.Mail.MailChannel": {
      "host": "smtp.example.ch",
      "port": "587",
      "sender": "geopilot@example.ch",
      "username": "geopilot"
    }
  }
}
```

Das Passwort gehört nicht in die Appsettings, sondern in eine Umgebungsvariable oder einen Vault:

```
Pipeline__ChannelConfigs__Geopilot.Pipeline.Channels.Mail.MailChannel__password=...
```

Der Kanal kennzeichnet das Passwort als geheim (`[SecretConfigValue]`): Es kommt nur aus der Basis-Konfiguration, und das Ausführungsprotokoll, das zu jedem [Zustellversuch](../../../GLOSSARY.md#zustellversuch) die Konfiguration des Kanals festhält, zeigt es nur als `**********`.

Ob das Mandat die Empfänger pflegt oder der [Reaktions-Satz](../../../GLOSSARY.md#reaktions-satz) sie festlegt, entscheidet die Definition. Hier trägt jedes Mandat seine Empfänger selbst ein und entscheidet, ob der Lieferant die Mail bekommt:

```yaml
channels:
  - id: info_mail
    implementation: Geopilot.Pipeline.Channels.Mail.MailChannel
    default_config:
      template: vorlagen/info-mail.html
reaction_sets:
  - id: ablage_mit_info_mail
    display_name:
      de: Ablage mit Info-Mail
    transfers:
      - id: ablage
        display_name:
          de: Ablage
        channel_id: ablage
    notifications:
      - id: info_mail
        display_name:
          de: Info-Mail
        channel_id: info_mail
        mandate_config:
          - key: to
            display_name:
              de: Empfänger der Info-Mail
          - key: cc
            display_name:
              de: Kopie an
          - key: includeSupplier
            display_name:
              de: Lieferant erhält die Info-Mail
```

## Template

Das Template ist eine HTML-Datei im Ressourcen-Verzeichnis. Es ist in der Sprache des Kunden geschrieben, geopilot wählt keine Sprache. Wer mehrere Sprachen braucht, schreibt den Text mehrfach hinein, etwa getrennt mit `<hr>`.

- **Betreff:** Der `<title>` ist der Betreff der Mail. Fehlt er oder ist er leer, startet geopilot nicht.
- **Platzhalter:** Ein Platzhalter setzt fertigen Text ein, ohne Schleifen und Bedingungen. Im Text sind alle Werte für HTML kodiert, im Betreff stehen sie als Text auf einer Zeile. Ein unbekannter Platzhalter, auch ein falsch geschriebener, hält den Start an.
- **Logo:** Das Template bringt es selbst mit, als Base64 im `src` eines Bildes (`<img src="data:image/png;base64,...">`). So zeigen es Outlook ab 2019 (ausser GIF), Outlook im Web, Apple Mail und Thunderbird, nicht aber Gmail und ältere Outlook-Versionen.
- **Änderungen:** geopilot liest das Template bei jedem [Zustellversuch](../../../GLOSSARY.md#zustellversuch) neu. Eine geänderte Datei gilt also auch für Mails, die noch warten.

| Platzhalter | Wert |
| --- | --- |
| `{{delivery_id}}` | Die Id der [Lieferung](../../../GLOSSARY.md#lieferung). |
| `{{delivered_at}}` | Wann die Lieferung erstellt wurde, in Ortszeit wie das [Löschfenster](../../../GLOSSARY.md#löschfenster), etwa `20.10.2026 10:00`. |
| `{{mandate_name}}`, `{{mandate_name:de}}` | Der Name des Mandats, mit Sprache in dieser Sprache. Fehlt der Name in ihr, gilt dieselbe Reihenfolge wie bei den Titeln im STAC-Katalog: Englisch, Deutsch, Französisch, Italienisch, dann jede weitere. |
| `{{supplier_name}}` | Der Name des Lieferanten, bei einer maschinellen Lieferung der Name des Clients. |
| `{{metadata}}`, `{{metadata:de}}` | Die Metadaten, die der Lieferant ausgefüllt hat, als Liste `Titel: Wert`, im Betreff mit Kommas getrennt. Mit Sprache stehen Titel und Optionen in dieser Sprache, sonst gilt dieselbe Reihenfolge wie beim Namen des Mandats. Leer gelassene Felder fehlen, Listen stehen mit Kommas, das Datum als `04.11.2026`, Zahlen mit Punkt als Dezimaltrennzeichen. Leer, wenn das Mandat keine Metadaten verlangt oder keines der Felder ausgefüllt ist. |
| `{{comment}}` | Der Kommentar des Lieferanten, mit seinen Zeilenumbrüchen. Leer, wenn er keinen geschrieben hat. |
| `{{files}}` | Die gelieferten Dateien als Liste, im Betreff mit Kommas getrennt. |

```html
<html>
  <head>
    <title>Neue Lieferung für {{mandate_name:de}}</title>
  </head>
  <body>
    <p>{{supplier_name}} hat am {{delivered_at}} die Lieferung {{delivery_id}} abgegeben:</p>
    {{files}}
    <p>{{comment}}</p>
  </body>
</html>
```

## Ablauf

- Die Mail geht an `to`, `cc` und `bcc`, und mit `includeSupplier` an den Lieferanten, sofern er eine Person mit Mail-Adresse ist. Bei einer maschinellen [Lieferung](../../../GLOSSARY.md#lieferung) geht sie an die aktiven Personen, die ein Admin für den Client verantwortlich gemacht hat, so wie die Zuordnung beim Versand steht; der Client selbst hat keine Adresse.
- Jede Adresse bekommt die Mail einmal, auch wenn sie mehrfach vorkommt, etwa der Lieferant, der zugleich in `to` steht. Sie steht im ersten Feld, das sie nennt, `To` vor `Cc` vor `Bcc`, ohne Unterschied zwischen Gross- und Kleinschreibung.
- Bleibt kein Empfänger, endet die [Reaktion](../../../GLOSSARY.md#reaktion) ohne Versand und ohne Fehler, mit einer Meldung dazu.
- Weist der Server einen Empfänger ab, geht die Mail an niemanden hinaus. Der Versuch scheitert mit der abgewiesenen Adresse in der Meldung und wird wiederholt wie jeder andere, zuletzt steht die Reaktion auf `Error`. Ein falscher Empfänger fällt so auf, statt still zu fehlen. Korrigiert wird er am Mandat, für die folgenden Lieferungen.
- Jeder andere Fehler des Servers zählt gleich: Der Versuch scheitert und wird wiederholt.
- Jeder Versuch schickt dieselbe Message-ID, `<Schlüssel>.<Id der Reaktion>@<Domain des Absenders>`. Der Schlüssel ist der SHA-256-Hash der Verarbeitungs-ID der Lieferung in ihrer üblichen Schreibweise (Kleinbuchstaben mit Bindestrichen), hexadezimal in Kleinbuchstaben. Anders als die Id der Lieferung unterscheidet er auch die Lieferungen zweier Instanzen, die von derselben Domain senden. Manche Mailserver verwerfen damit eine Wiederholung. Garantiert ist das nicht: Scheitert ein Versuch, nachdem der Server die Mail angenommen hat, kann sie zweimal ankommen.
- Nach dem Versand steht im Log die Message-ID mit Server und Anzahl Empfänger, aber ohne Adressen. Mit ihr findet sich die Mail im Log des Mailservers.

## Personendaten

Die Mail trägt, soweit das Template sie verwendet, den Namen des Lieferanten und seinen Kommentar, und mit `includeSupplier` geht sie an seine Adresse, bei einem Maschinen-Client an die Adressen der [verantwortlichen Personen](../../../GLOSSARY.md#verantwortliche-person). Weist der Server eine dieser Adressen ab, steht sie in der Meldung der [Reaktion](../../../GLOSSARY.md#reaktion) und damit im Ausführungsprotokoll und im Log. Die Adressen unter `to`, `cc` und `bcc` hält das Ausführungsprotokoll mit der Konfiguration jedes Zustellversuchs fest, die Adresse des Lieferanten nicht.

## Betrieb

- geopilot startet nicht, wenn der [Kanal](../../../GLOSSARY.md#kanal) seine Konfiguration abweist: ein Template ohne Titel oder mit unbekanntem Platzhalter, eine ungültige Adresse in der Definition, ein Benutzername ohne Passwort oder umgekehrt, oder eine Anmeldung ohne Verschlüsselung. Ungültige Adressen an einem Mandat lehnt das Speichern des Mandats ab.
- Das Zertifikat des Servers wird immer geprüft. Ein Server mit einem eigenen Zertifikat braucht dessen Aussteller im Zertifikatsspeicher der Installation.
- Angemeldet wird nur mit Benutzername und Passwort, nicht mit OAuth. Microsoft 365 schaltet die Anmeldung mit Passwort für SMTP ab Ende 2026 standardmässig ab, ein Admin kann sie wieder einschalten.
- Lokal fängt Mailpit aus dem Docker Compose die Mails ab: SMTP auf Port 1025 ohne Verschlüsselung und Anmeldung, die Mails unter http://localhost:8025.
