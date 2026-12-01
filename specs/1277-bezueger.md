# Ein System, dem eine Reaktion die Lieferung meldet, kann ihre Dateien laden (#1277)

## Begriffe

- **Bezüger** (neu im Glossar): Ein Maschinen-Client, den ein Admin an einem Mandat einträgt, damit er die Dateien jeder [Lieferung](../GLOSSARY.md#lieferung) des Mandats lädt, sobald sie abgeschlossen ist. Auf «weitergegeben» wartet er nicht: Die [Reaktionen](../GLOSSARY.md#reaktion) eines [Reaktions-Satzes](../GLOSSARY.md#reaktions-satz) laufen in keiner festen Reihenfolge, und eine davon kann es sein, die ihm die Lieferung meldet. Den STAC-Katalog sieht ein Bezüger dadurch nicht, und ein deaktivierter Client lädt nichts. Im Code: `Mandate.Consumers`, Tabelle `MandateConsumer`.
  _Übersetzungen_: EN consumer, FR un consommateur, IT un consumatore
  _Vermeiden_: Empfänger (so heissen die Adressaten der [Info-Mail](../GLOSSARY.md#info-mail))

  Englisch heisst so auch, wer ein Topic einer Queue liest. Meist ist das dasselbe System, das danach die Dateien lädt, darum bleibt der Begriff.

## Umsetzung

**Bezüger am Mandat.** `Mandate` bekommt `Consumers` (`List<MachineClient>`), n:m über die neue Tabelle `MandateConsumer`; ein Client kennt die Mandate nicht, die er bezieht. Die Migration legt nur die Tabelle an. Die Admin-Endpunkte des Mandats behandeln die Bezüger wie die Organisationen: `GET` liefert sie mit, `POST` und `PUT` übernehmen sie per Id im selben Request wie das Mandat, unbekannte Ids fallen still weg, und eine Änderung steht in keinem Log. Ohne `MachineDelivery:Enabled` behandelt `MandateController` sie wie den Key: Gespeicherte bleiben, mitgeschickte werden ignoriert (Log auf Information), und `Create` setzt keine.

**Download.** `GET api/v1/delivery/assets/{assetId}` ist anonym erreichbar und gibt eine Datei heute heraus, wenn der STAC-Katalog dem Aufrufer ihre Lieferung zeigt. Das bleibt. Neu gibt er sie auch heraus, wenn alles zutrifft:

- `MachineDelivery:Enabled` ist gesetzt,
- das Token gehört einem aktiven Maschinen-Client (`GetSupplierOrDefaultAsync`),
- der Client ist Bezüger des Mandats der Lieferung,
- das Löschfenster der Lieferung ist geschlossen.

Wie es um die Weitergaben steht und was `StacAccess` des Mandats sagt, zählt dafür nicht. In jedem anderen Fall bleibt es beim 404, das der Endpunkt heute für eine Datei gibt, die der Aufrufer nicht sehen darf. Ein Download als Bezüger steht mit der Id des Clients und der Lieferung im Log (Information).

Ist der Aufrufer ein registrierter Maschinen-Client, fragt der Download die Admin-Policy nicht, denn ein Client ist nie Admin. Sonst schreibt `GeopilotUserResolver` bei jedem Download eines Bezügers die Warnung, ein Client könne nicht als Person handeln.

**Was ein Kanal über die Dateien weiss.** `IDeliveryFile` nennt neben Name und Inhalt:

| Eigenschaft | Bedeutung | Herkunft |
| --- | --- | --- |
| `GetSizeAsync(CancellationToken)` | Grösse in Bytes | Asset-Store, bei jedem Aufruf |
| `Sha256` | SHA-256 des Inhalts, hexadezimal in Kleinbuchstaben | `Asset.FileHash` |
| `DownloadPath` | Pfad zum Download relativ zur Adresse von geopilot, etwa `api/v1/delivery/assets/42` | `StacConverter.AssetPath`, dieselbe Stelle wie die Asset-Links im STAC-Katalog |

`ReactionWorker` gibt dafür zu jeder Datei die Id und den Hash des Assets mit. Was geopilot über eine Datei gespeichert hat, ist eine Eigenschaft. Was im Store liegt, gibt `IDeliveryFile` asynchron heraus, die Grösse also wie den Inhalt (`OpenReadAsync`): Liegen die Lieferdateien nicht auf der Disk, ist sie ein Aufruf über das Netz, den der Kanal abbrechen können muss. `AssetFile` fragt dafür den Store, nicht einen Pfad auf der Disk, und `IAssetFileStore` bekommt eine asynchrone Methode für die Grösse. So fasst nur ein Kanal, der die Grösse braucht, die Datei an. Ablage und Mail nutzen die neuen Werte nicht.

**Formular.** Feld «Bezüger» (EN Consumers, FR Consommateurs, IT Consumatori) im Mandatsformular neben den Organisationen, mit den Maschinen-Clients zur Auswahl, gebaut wie das Feld der Maschinen-Clients einer Organisation. Gespeichert wird es mit dem Mandat. Das Feld und das Laden von `api/v1/machineclient` gibt es nur mit `machineDeliveryEnabled`; ohne Feld trägt der Payload keine Bezüger.

**Reihenfolge.** Ein PR mit drei Commits: Bezüger und Download, die Angaben zu den Dateien für Kanäle, das Formular.

**Doku.**

- `GLOSSARY.md`: Bezüger.
- `docs/MaschinelleLieferung.md`: Ein Client erreicht neben `api/v1/submission*` als Bezüger die Dateien abgeschlossener Lieferungen seines Mandats. Ohne die Fähigkeit bleiben die Bezüger eines Mandats und laden nichts.
- XML-Doku von `Mandate.StacAccess` und `StacAccess`: Bezüger laden ohne den Katalog.
- CHANGELOG unter Added: Admins tragen an einem Mandat Maschinen-Clients als Bezüger ein, die die Dateien jeder abgeschlossenen Lieferung des Mandats laden, ohne auf ihre Weitergaben zu warten.

## Code-Review

- `DeliveryController`, die Prüfung, ob ein Aufrufer eine Datei laden darf: Autorisierung an einem anonym erreichbaren Endpunkt.
- `MandateController`, wo die Bezüger gesetzt werden: Sie vergeben das Recht zum Download.

## Prüfung

- `DeliveryControllerTest`: Ein Bezüger lädt nach dem Löschfenster, auch wenn eine Weitergabe offen ist oder auf `Error` steht und der STAC-Katalog des Mandats nur Admins zeigt. 404 bei offenem Löschfenster, für ein Mandat, dessen Bezüger er nicht ist, als deaktivierter Client, für eine gelöschte Lieferung, für eine Person, ohne Token und ohne `MachineDelivery:Enabled`. Ein Download als Bezüger fragt die Admin-Policy nicht.
- `MandateControllerTest`: `Create` und `Edit` speichern die Bezüger. Ohne `MachineDelivery:Enabled` setzt `Create` keine, und `Edit` behält die gespeicherten.
- `ReactionWorkerTest`: Der Kanal bekommt zu jeder Datei Hash und Pfad, wie sie das Asset nennt, und `GetSizeAsync` gibt die Grösse, die der Store nennt.
- Cypress `mandates.cy.ts`: Das Formular zeigt die gespeicherten Bezüger und schickt die gewählten im Body des Mandats. Ohne `machineDeliveryEnabled` zeigt es kein Feld, ruft `api/v1/machineclient` nicht auf und schickt keine Bezüger.
- Smoke-Test: Ein Mandat, dessen STAC-Katalog nur Admins sehen, mit einem Reaktions-Satz, dessen Ablage scheitert, weil ihr Zielordner schon besteht. Ein Maschinen-Client ist Bezüger. Nach dem Löschfenster lädt er mit seinem Token eine Datei, deren SHA-256 dem des Assets entspricht, und das Log zeigt keine Warnung dazu. Ohne Token kommt 404.
