# UI-Entwurf Web-Anwendung (Issue #16)

Freigegebener Entwurf, erstellt mit Claude Design: https://claude.ai/artifact/DN8MzaTFFRv2AFFysNMYzx (privat). Maßgeblich im Repo sind die statischen Mockups:

| Datei | Ansicht |
|---|---|
| `akte.html` | Patientenakte mit Chat, hell |
| `akte-dunkel.html` | Patientenakte mit Chat, dunkel |
| `patienten.html` | Patientensuche (Startseite) |

Alle Werte und Namen in den Mockups sind erfunden. Die Mockups zeigen Aussehen und Anordnung; Texte, Daten und Zustände (Laden, leer, Fehler) kommen aus der bestehenden App. Weggelassenes (z. B. Tabellenspalten, Chart-Wertetabelle, Kontaktliste) bleibt in der App erhalten.

## Farben und Form

Farb-Tokens (hell/dunkel) stehen als CSS-Variablen im `<style>` jedes Mockups. Dark/Light folgt weiter der Systemeinstellung (`prefers-color-scheme`); die Klasse `.dark` dient nur dem Mockup.

- Schrift Outfit, in der App selbst gehostet (kein externer Server; die Mockups laden sie von Google Fonts)
- Karten: Radius 18px, Innenabstand 24px, dezenter Schatten; Kartenabstand 20px
- Buttons und Segmente: Radius 10px, mindestens 44px hoch

## Aufbau

- Hinweisbalken "Synthetische Daten …" ganz oben, darunter indigo Kopfleiste
- Akte: Tab-Leiste (Anker auf Abschnitte) mit Patientenstammdaten rechts
- Schmale linke Navigation, aktiver Eintrag als helle Pille
- Hauptkarte: Segment-Umschalter HbA1c/Blutdruck, Zeitraum 1J/5J/Alles, letzter Wert groß, Delta-Badge zur vorherigen Messung (erst ab zwei Werten), Liniendiagramm
- Raster: Donut "Kontakte nach Art", Diagnosen und Medikation gruppiert/aufklappbar, Beobachtungen
- Chat als rechte Spalte; bei schmaler Breite bricht alles untereinander um

## Gegenüber heute neu

Messgrößen-Umschalter, Zeitraumwahl, Delta-Badge, Donut. Gewollt und Teil von #16.
