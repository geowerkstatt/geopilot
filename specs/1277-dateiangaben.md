# Ein Kanal kennt Grösse und SHA-256 jeder Datei einer Lieferung (#1277)

## Umsetzung

`IDeliveryFile` nennt neben `Name` und `OpenReadAsync`:

| Mitglied | Bedeutung | Herkunft |
| --- | --- | --- |
| `GetSizeAsync(CancellationToken)` | Grösse in Bytes | Asset-Store, bei jedem Aufruf |
| `Sha256` | SHA-256 des Inhalts, hexadezimal in Kleinbuchstaben | `Asset.FileHash` |

Was geopilot über eine Datei gespeichert hat, ist eine Eigenschaft. Was im Store liegt, gibt `IDeliveryFile` asynchron heraus, die Grösse also wie den Inhalt: Liegen die Lieferdateien nicht auf der Disk, ist sie ein Aufruf über das Netz, den der Kanal abbrechen können muss. `IAssetFileStore` bekommt dafür eine asynchrone Methode für die Grösse, und `AssetFile` fragt sie, statt einen Pfad auf der Disk zu lesen. So fasst nur ein Kanal, der die Grösse braucht, die Datei an. Den Hash liest `ReactionWorker` zusammen mit den Namen aus den Assets der Lieferung.

Den Inhalt gibt `OpenReadAsync` schon heute als Stream heraus. Ein Kanal, der die Dateien selbst übergibt, etwa per FTP, kommt damit aus; einen Pfad auf der Disk bekommt er weiterhin nicht. Ablage und Mail nutzen die neuen Angaben nicht.

## Prüfung

- `ReactionWorkerTest`: Der Kanal bekommt zu jeder Datei den Hash, den ihr Asset nennt, und `GetSizeAsync` gibt die Grösse, die der Store nennt.
- Test von `PhysicalAssetFileStore`: Die Grösse ist die Länge der Datei auf der Disk, für eine fehlende Datei kommt `FileNotFoundException` wie bei `OpenFile`.

Einen Smoke-Test gibt es nicht, weil noch kein Kanal die Angaben nutzt.
