# November 2026 – Session-Zusammenfassung

Zusammenfassung von 23 Sitzungsprotokollen aus `docs/history/`
(03.–27.11.2026). Die Protokolle wurden thematisch pro Tag gruppiert;
die unveränderten Quelldateien stehen unter `docs/history/2026/11/_source/`.

---

## 03.11.2026 – Inference-Log-Payload

### Anzeige des Request-Payloads
- Die Nutzeranfrage untersuchte, warum in einem aufgeklappten Inference-Log
  `Request payload unavailable for this entry.` angezeigt wird.
- Der Ablauf blieb als geplante Untersuchung dokumentiert; keine Korrektur oder
  Validierung wird als abgeschlossen berichtet.
- Dateinamen: `20261103-102301.md`

---

## 04.11.2026 – vLLM-XPU-Geräteerkennung und Worker-Handshake

### BrokenPipe-Regression und Worker-Lebenszyklus
- Die XPU-Ausgabe wurde auf `BrokenPipeError` während des `spawn`-Starts des
  vLLM EngineCore untersucht.
- Als Ursache der wiederholten Geräteerkennungs-Timeouts wurde ein synchroner
  `Console.In.ReadToEndAsync`-Lebenszyklus im Worker identifiziert.
- Der Lifetime-Wait wurde auf einen dedizierten Task verlagert; Broker und Worker
  erhielten einen JSON-basierten Handshake und eine tolerante Ausgabe-Analyse.
- Die live bestätigten Inferenz- und `/backends`-Läufe blieben offen, weil aktive
  Studio-Sitzungen und der Build-Gate nicht sicher unterbrochen werden konnten.
- Dateinamen: `20261104-122109.md`

---

## 06.11.2026 – VS Code Provider und GPU-Unlock

### Copilot-Local-Modell-Tags
- Fehlende Copilot-Local-Modelle und Tool-Calling-Tags wurden auf die fehlende
  Provider-Capability `toolCalling` zurückgeführt.
- `/v1/models` und Provider-Mapping wurden auf unterstützte Tool-Aufrufe
  aktualisiert und mit Fokusregressionen abgesichert.
- Das aktive Studio-Testfenster blieb zur Vermeidung fremder Sitzungsstopps
  unvollständig validiert.
- Dateinamen: `20261106-000000.md`

### RTX-4070-GPU-Unlock
- Das experimentelle Kernelmodul `gpu-unlock-ada 1.1.1` wurde für beide installierten
  Kernel gebaut und installiert.
- Nach einem vom Nutzer ausgeführten Kaltstart bestätigte das Kernel-Log den
  Unlock; `nvidia-smi` erkannte die RTX 4070 weiterhin.
- Ein Q4/CUDA-12-Studio-Benchmark erreichte 114,07 Client-/104,74 Server-Tok/s
  als Median ohne vorheriges Stock-Baseline.
- Kein kausaler Unlock-Geschwindigkeitsgewinn wurde behauptet.
- Dateinamen: `20261106-081047.md`

---

## 08.11.2026 – CUDA-Chat, Audio und Visem-Cues

### CUDA-Nachricht und VRAM-Druck
- Ein Studio-Prozessende während eines Llama-CUDA-Chats wurde untersucht.
- Der interne Chat lief mit 16 GPU-Layern, 32768 Kontext und ausgegebenem
  `CUDA-Test OK` erfolgreich.
- Die ursprüngliche 128k/All-Layer-Konfiguration blieb wegen VRAM-Druck
  unbewiesen; kein OOM als kausale Ursache wurde festgelegt.
- Dateinamen: `20261108-135045.md`

### Avatar-Audiochat
- SignalR-Audiochat mit PCM16-Mikrofonstream, serverseitiger VAD,
  Whisper.cpp, Chat-Streaming und Piper-TTS wurde implementiert.
- Nichtleerer Abschlusstext löste Playback-Bestätigung aus; leere Segmente wurden
  korrigiert.
- Ein fokussierter VAD-Testlauf bestand 4/4 Tests; Whisper-/Piper-Laufzeit blieb
  von lokal installierten Dateien und Modellen abhängig.
- Dateinamen: `20261108-150134.md`

### Zeitbasierte Visem-Cues
- Rhubarb Lip Sync wurde als geeigneter Offlinelösungsansatz für WAV-basierte
  Visem-Cues identifiziert.
- Die eigentliche Cue-Implementierung blieb offen; eine textbasierte
  Zeitabschätzung wurde ausdrücklich nicht eingeführt.
- Dateinamen: `20261108-181651.md`

---

## 12.11.2026 – Repository-Synchronisierung

### Esi.AI-Sync
- Der lokale `main`-Branch wurde mit `origin/main` über einen Merge-Commit
  synchronisiert.
- Die Synchronisierung bestätigte 0 Commits voraus und 0 hinter dem Remote.
- Dateinamen: `20261112-142811.md`

---

## 26.11.2026 – Repositorybereinigung und Copilot-Grundlage

### Submodule und Projektwiederherstellung
- Projektreferenzen wurden durch Wiederherstellung der Fluent-UI-v5-Projekte
  repariert; NuGet-Restore und ein Build mit 0 Fehlern wurden erreicht.
- OmniRoute wurde vollständig aus Submodule, Arbeitsbaum und Referenzen entfernt.
- Elsa Core und Elsa Studio wurden aus dem Repository entfernt; WorkflowEngine.NET
  blieb erhalten.
- Der Fluent-UI-Fork wurde auf den aktuellen v5-Stand rebasiert und der
  fork-spezifische NU1603-Fix erhalten.
- Dateinamen: `20261126-131451.md`, `20261126-140508.md`,
  `20261126-141625.md`, `20261126-142448.md`, `20261126-204103.md`,
  `20261126-205837.md`

### Copilot-Framework und Monaco
- Copilot SDK 2.0.3 wurde als serverseitiges Sessionframework eingebunden.
- Neue DTO-/CRUD-/Streaming-Verträge wurden in `Esi.AI.Models`, `IDataService`,
  `DataHub`, `DataService` und dem Copilot-Service verdrahtet.
- Der `/copilot`-Monaco-Workbench, Accountstatus, Modellliste und
  GitHub-Device-Login wurden implementiert.
- Drei Prompt-Builder-Tests bestanden; Live-Enterprise-Copilot-Zugriff blieb durch
  Organisationsrichtlinien und fehlenden Account-Seat blockiert.
- Dateinamen: `20261126-143248.md`

---

## 27.11.2026 – Copilot-UI und Luna-Autorisierung

### Copilot-Assembly und Workbench
- Das Copilot-Framework wurde aus `Esi.AI.Script` in die eigene Assembly
  `Esi.AI.Copilot` verschoben.
- Wiederverwendbare Workbench-, Composer- und Session-Sidebar-Komponenten,
  Monaco-Editor und drei resizable Spalten wurden eingeführt.
- Attachments, Agent-Modus, Modell, Effort, Kontext, Berechtigungen und Sandbox-
  Steuerung wurden in der VS-Code-ähnlichen Oberfläche verfügbar gemacht.
- Dateinamen: `20261127-082213.md`, `20261127-110227.md`,
  `20261127-111505.md`, `20261127-113154.md`

### Geräte-Login und Textkontrast
- Der Copilot-SDK-Login wurde serialisiert, um gleichzeitiges
  `login flow is already advancing` zu verhindern.
- Hell-/Weißtext wurde für Nachrichten, Rollen, Titel, Status und
  Session-/Pane-Flächen gesetzt.
- Dunkler Text in Copilot-Benutzernachrichten und globalen
  Artikelüberschreibungen wurde korrigiert.
- Dateinamen: `20261127-120000.md`, `20261127-125658.md`,
  `20261127-130104.md`, `20261127-130945.md`

### Luna-Autorisierungsstatus
- Luna blieb als Modelloption erhalten, während Enterprise-Richtlinie und
  fehlender Copilot-Seat den SDK-Send zunächst blockierten.
- Nach Reaktivierung lieferte der direkte Copilot-CLI-/Studio-Luna-Pfad
  erfolgreiche Antworten.
- Dateinamen: `20261127-120000.md`, `20261127-125658.md`

---

## Gesamtergebnis November
- Repositoryzustand: Submodulebereinigung, Fluent-v5-Rebase und Projektwiederherstellung
  wurden abgeschlossen.
- Studio/Copilot: Die Copilot-SDK-/Monaco-Integration, eigene Assembly,
  Session-Sidebar, drei resizable Workbench-Spalten und dunkle UI wurden
  implementiert.
- Luna/SDK: Die Enterprise-Autorisierung blieb zeitweise blockiert; nach
  Freigabe wurden erfolgreiche Studio-/CLI-Antworten dokumentiert.
- CUDA: Der interne Llama-CUDA-Chat war mit reduzierten Kontext-/VRAM-Einstellungen
  erfolgreich; 128k/All-Layer blieb unbewiesen.
- GPU-Unlock: Die RTX-4070-Aktivierung wurde protokolliert, aber ohne
  Stock-Baseline kein kausaler Speedup behauptet.
- Audio: Implementierung und VAD-Testpass lagen vor; Piper-/Whisper-Laufzeit
  und Visem-Analyzersetup blieben in Abhängigkeit lokaler Artefakte bzw. offen.
- vLLM XPU: BrokenPipe- und Worker-Lifetime-Regressionskorrekturen lagen vor,
  Live-Geräteerkennung und Modellladevalidierung blieben durch aktive Session-
  und Build-Gates blockiert.
- Offene Punkte: Live-Provider-/ModelLoads, Audio-Visem-Cues,
  vLLM-XPU-Geräterouting und vollständige Copilot-Enterprise-Validierung.
