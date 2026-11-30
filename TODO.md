# TODO

## Fortschrittsanzeige und Warteschlange

1. **Fortschritt ist nicht nachvollziehbar**
   Während der Berechnung ist nur die ProgressBar zu sehen. Es fehlt die Info,
   welche Datei gerade berechnet wird und wie viele Dateien insgesamt bzw. noch
   offen sind (z. B. „Datei 3 von 12“).

2. **ProgressBar springt und flackert bei mehreren Aufträgen**
   Werden zwei Dateien oder zwei Dateilisten nacheinander gestartet, springt die
   ProgressBar zwischen den Listen hin und her und flackert.
   - Es darf nur **eine** gemeinsame Warteschlange geben.
   - Die ProgressBar zeigt den Fortschritt über **alle** Dateien als Ganzes.

3. **Detailfenster zur Warteschlange**
   Klick auf die ProgressBar (und/oder Tooltip) öffnet ein Fenster mit:
   - der Datei, die gerade berechnet wird,
   - der Liste der noch ausstehenden Dateien.

   Idee: pro Laufwerk jeweils eine Datei parallel berechnen (verschiedene
   Laufwerke bremsen sich nicht gegenseitig aus).

4. **Reihenfolge / Priorität ändern**
   Im Detailfenster Dateien in der Warteschlange nach oben/unten schieben bzw.
   priorisieren können.
