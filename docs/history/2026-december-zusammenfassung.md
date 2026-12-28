# Dezember 2026 – Session-Zusammenfassung

Zusammenfassung von 79 Sitzungsprotokollen aus dem Zeitraum 05.–23.12.2026.
Die Tagesdateien liegen unter `docs/history/2026/12/`; die unveränderten Quelldateien
stehen unter `docs/history/2026/12/_source/`.

---

## 05.12.2026 – Git-Synchronisierung, Modellwahl und XPU-Qwen4-Sperren
- Repository-Aktualisierung und Submodule-Synchronisierung abgeschlossen; mehrere
  unabhängige Repositories wurden auf den aktuellen Stand gebracht.
- Git-Divergenzen und Pull-Konflikte wurden teilweise in Fluent-UI-Submodulen durch
  einen Merge bereinigt.
- Die Qwen4-35B-Eignung für die Intel Arc Pro B70 wurde untersucht; vLLM blieb wegen
  fehlender Qwen4-/Qwen4Exp-Unterstützung, GGUF-Registrierung und stabiler XPU-Kernel
  blockiert.
- Datenträgerbereinigung wurde vorbereitet oder durchgeführt, darunter Pip-, uv-,
  vLLM-, Browser- und Copilot-Caches.
- Quelldateien: `20261205-155435.md`, `20261205-160329.md`,
  `20261205-161415.md`, `20261205-162304.md`, `20261205-162738.md`,
  `20261205-163403.md`, `20261205-165957.md`, `20261205-203930.md`

## 06.12.2026 – LLamaSharp-Migration, esiLLM-Fortschritt und Modelltests
- LLamaSharp und llama.cpp wurden aktualisiert und eigene SYCL-/Geräte-Patches
  migriert; CI für mehrere Linux-, Windows- und macOS-Ziele sowie Vulkan/SYCL/CUDA-
  Tests wurden erfolgreich ausgeführt.
- Der Esi.AI-Submodul-Pin wurde auf den getesteten LLamaSharp-Stand aktualisiert;
  ein Esi.AI-PR wurde geschlossen und die Änderungen direkt in `main` gemerged.
- Native esiLLM-Fortschritte umfassten GGUF-, Quantization-, HC-, DeltaNet-, GQA-,
  MoE-, PLE-, MTP- und Streaming-Bausteine; mehrere Testsuites erreichten 40 oder
  mehr erfolgreiche Tests.
- Die native Vollvorwärts-/Vision-Pipeline blieb offen oder blockiert.
- Open-Source-Funding wurde mit einem EUR-50.000-Hardwareziel und einem
  GitHub-Sponsors-Entwurf vorbereitet.
- Datenträgeranalyse und gezielte Bereinigung bestätigten große Modelle,
  virtuelle Umgebungen und Caches als Hauptverbraucher.
- Quelldateien: `20261206-121918.md`, `20261206-125450.md`,
  `20261206-130904.md`, `20261206-135501.md`, `20261206-155753.md`,
  `20261206-173244.md`, `20261206-203846.md`

## 07.12.2026 – Studio-Ladevorgänge, Qwen3.8-Wiederherstellung und GPU-Benchmarks
- Esi.AI Studio korrigierte einen Datenbank-Concurrency-Pfad und führte einen
  erfolgreichen Qwen3.8-vLLM/XPU-Umfeld-Restore durch.
- Das XPU-Profil erreichte einen Studio-Browser-Chat mit MTP2 und 131072 Kontext;
  gemessene MTP2-/MTP4-Ergebnisse lagen unter dem historischen Baselinebereich.
- Qwen3.8, Qwen4, Benchmark-Artefakte und W4A16-Dateien wurden lokal bzw. auf NAS
  geprüft; mehrere Qwen4-XPU-Ladewege blieben wegen Engine-Unterstützung blockiert.
- Native esiLLM erhielt Streaming-, Sampler-, GPU-Executor- und
  heterogene-Hardware-Fortschritte.
- Quelldateien: `20261207-102246.md`, `20261207-104800.md`,
  `20261207-130449.md`, `20261207-141706.md`, `20261207-144847.md`,
  `20261207-160529.md`, `20261207-162631.md`, `20261207-180000.md`,
  `20261207-190406.md`

## 09.12.2026 – Datenbankseeding, Modellbibliothek und Backend-Matrix
- Referenz- und Benchmark-Konfigurationen wurden als deterministische
  Seed-Datensätze wiederhergestellt und auf kanonische GUIDs normalisiert.
- Die Modellbibliothek wurde auf `/home/llm/models` als einzigen lokalen
  Modellverzeichnis-Pfad korrigiert; Hugging-Face-IDs und kompatible Backends
  wurden ergänzt.
- Split-GGUF-Shards wurden zu einem Modellkarten-Eintrag zusammengeführt.
- Backends wurden auf Live-Profil-/Pfadbindung und Matrixsichtbarkeit geprüft;
  fehlende Hardware-Routen oder Qwen3.8-Artefakte verhinderten mehrere Live-Läufe.
- Quelldateien: `20261209-085327.md`, `20261209-092551.md`,
  `20261209-093657.md`, `20261209-095430.md`, `20261209-100030.md`,
  `20261209-103600.md`, `20261209-105835.md`, `20261209-112350.md`,
  `20261209-130400.md`, `20261209-135826.md`

## 12.12.2026 – B70-Geräterkennung und esiLLM-Hardwarepool
- Verwaiste Studio-/Testprozesse wurden bereinigt und der native esiLLM-Stand neu
  validiert.
- Die Arc-Pro-B70-Erkennung wurde repariert: XE/OpenCL, Level Zero und DRI-Zugriff
  wurden geprüft und die RTX-4070-/B70-Geräteauswahl erweitert.
- Der heterogene GPU-Tierplan und die OpenCL-Geräteauswahl wurden implementiert;
  die vollständige esiLLM-Suite erreichte 35–39 bestandene Tests.
- Quelldateien: `20261212-201811.md`, `20261212-210503.md`,
  `20261212-220054.md`, `20261212-223447.md`

## 13.12.2026 – Native esiLLM-Funktionalität und Vision-Grenze
- Native Streaming-Generierung, Sampling, Stop-Sequenzen, Tool-Prompting,
  JSON-Tool-Aufruf, PLE, MTP, Host-RAM-, RTX-4070- und B70-Routing wurden
  zusammengeführt.
- Die vollständige esiLLM-Test-Suite erreichte 42–43 bestandene Tests.
- Native Vision blieb kontrolliert als nicht abgeschlossen markiert: Der
  Qwen3VL-Prototyp ist vorhanden, aber Patch-, 27-Block-, M-RoPE-, Merger- und
  Projektorvalidierung fehlt.
- Quelldateien: `20261213-005202.md`

## 15.12.2026 – Native Vision und Beschränkungsstatus
- Die native Vision-/mmproj-Umsetzung wurde als laufender Entwicklungsblock
  dokumentiert.
- Keine Vision-Produktfreigabe wurde ausgesprochen; die Runtime lehnt
  Bildanfragen bis zur Referenzvalidierung ab.
- Quelldateien: `20261215-110847.md`

## 16.12.2026 – Nvidia-Vision, GPU-Kerne und Benchmark-Baselines
- Ein Xe-/OpenCL-Hard-Lockup wurde auf Intel-Visiondispatch zurückgeführt;
  native Vision wurde auf NVIDIA-Routing beschränkt und GPU-Warteschlangen serialisiert.
- Eine reale NVIDIA-Visionkodierung erzeugte finite 576×2048-Projektionswerte;
  persistente IQ4_XS/Q4_K/Q8_0-GEMV- und OpenCL-Pfade wurden implementiert.
- Direct Q5_K/Q6_K-Versuche wurden nach Buildproblemen verworfen; das produktive
  Baseline-Blot blieb das 256,7-Sekunden-Ergebnis für vier Tokens.
- Quelldateien: `20261216-145724.md`, `20261216-183948.md`,
  `20261216-215612.md`

## 17.12.2026 – PLE, GQA, KV-Residency und Benchmark-Stopps
- GPU-IQ4_NL-PLE-Gather, GPU-GQA für 16 Query-/2 KV-Heads und persistente
  OpenCL-KV-Append-Puffer wurden implementiert und gegen Referenzen geprüft.
- Mehrere 16-/4-Token-Benchmarks wurden mit Completion-/Timeout-Grenzen begrenzt;
  neue vollständige Ergebnismessungen wurden nicht behauptet.
- Das 128k-/40-Tok/s-Ziel blieb offen.
- Die Backend-Matrix, Strata-Konfiguration und neue Geräte-/Statuskategorien
  wurden weiter konkretisiert.
- Quelldateien: `20261217-093007.md`, `20261217-094415.md`,
  `20261217-095149.md`, `20261217-100811.md`, `20261217-105247.md`,
  `20261217-111818.md`, `20261217-113252.md`

## 18.12.2026 – Strata-/XeServe-Benchmarks, Studio und Gerätefehler
- Die doppelte Intel-Geräteanzeige wurde auf integrierte UHD-630 versus
  diskrete Arc-B70-Erkennung korrigiert; Strata zeigt nur die B70.
- Studio-Strata, Semantic-Kernel-Orchestrierung, OpenAI-kompatible Loopback-,
  SSE-, Geräte-, Profil- und Backend-Anforderungswege wurden implementiert bzw. korrigiert.
- Ein erfolgreicher XeServe-v0.9.0-Test auf der Arc B70 erreichte 181,70 Ende-
  zu-Ende-Tok/s bei 1207 Completion-Tokens und 256K-Kontext.
- Strata-Intel-Qwen4 blieb bei Sampling- bzw. Lang-Prompt-SIGSEGV-Problemen
  instabil; Greedy-Kurzläufe und ein `STRATA_OLD_SAMPLER=1`-Studio-Pfad liefen,
  während echter Lang-Prompt-Prefill weiterhin offengebliebene Upstream-Fehler zeigte.
- NVIDIA-Strata-/Studio-Läufe liefen in einzelnen Chats erfolgreich und erreichten
  mehr als 170 Tok/s bei 256K; NVIDIA bleibt durch lokale Container-/VRAM-Grenzen
  begrenzt.
- OpenVINO, Docker-/NVIDIA-Container-Toolkit- und Backend-Anforderungsprobleme
  wurden untersucht; Docker-Umstellung blieb teilweise offen.
- Quelldateien: `20261218-091646.md`, `20261218-092342.md`,
  `20261218-094521.md`, `20261218-102303.md`, `20261218-111659.md`,
  `20261218-112729.md`, `20261218-113412.md`, `20261218-123054.md`,
  `20261218-124859.md`, `20261218-172117.md`, `20261218-183824.md`,
  `20261218-222433.md`, `20261218-225604.md`, `20261218-231036.md`,
  `20261218-233556.md`

## 19.12.2026 – XeServe-v0.9.0-Installation und Validierung
- XeServe-v0.9.0 wurde per GHCR-Container mit Arc-B70-Geräteroute vorbereitet.
- XeBit4.9-Checkpoint und PLE-Tabelle wurden lokal bzw. NAS-seitig verifiziert.
- XeServe lieferte ein direktes OpenAI-Chat-Ergebnis mit HTTP 200,
  1207 Completion-Tokens, TTFT 83 ms und 181,70 Ende-zu-Ende-Tok/s.
- Der Container und Port 8000 wurden anschließend sauber bereinigt.
- Quelldateien: `20261219-132522.md`, `20261219-132645.md`,
  `20261219-140737.md`

## 20.12.2026 – Studio-Qwen4-Chat, NVIDIA und Intel
- Ein NVIDIA-Strata-Chat lief über Studio mit der RTX 4070 und lieferte die
  eindeutige Antwort `NVIDIA_STUDIO_CHAT_OK`.
- Ein Intel-B70-Chat reproduzierte einen SYCL-SIGSEGV nach dem ersten oder
  Startverifikationstoken.
- Gesampelte, temperaturabhängige Intel-Anfragen wurden als Absturzursache
  eingegrenzt; `STRATA_OLD_SAMPLER=1` stabilisierte Studio-Greedy-/Kurzläufe.
- Echter 64K-/128K-Prefill blieb auf dem Intel-SYCL-Enginepfad instabil.
- Quelldateien: `20261220-160450.md`, `20261220-181019.md`

## 21.12.2026 – Gemeinsamer 128K-Benchmark und Docker-Migration
- Das gemeinsame 128K-V2-Template mit 127850 Wiederholungen und Mindest-
  Promptanzahl wurde implementiert und getestet.
- Kein Backend bestand den gemeinsamen 128K-Abschluss: Intel erhielt 503/
  Engine-Stopp, NVIDIA meldete 128035 Prompt-Tokens und beendete bei 118784
  gelesenenen Tokens.
- Die Backend-Inferenzmigration in Docker/OpenAI-Container wurde begonnen:
  LLama, OpenVINO, vLLM, Strata und XeServe wurden in `Esi.AI.Backend`
  zusammengeführt; native Installer-/Laufzeitpfade wurden entfernt.
- Studio-Build und Backend-Audits liefen; Live-Inferenz blieb für mehrere
  NVIDIA-/vLLM-Pfade extern blockiert.
- Quelldateien: `20261221-123300.md`, `20261221-202316.md`

## 22.12.2026 – Split-GGUF, Docker-Benchmarks und Container-Audit
- Split-GGUF-Sets werden nur bei vollständigem, zusammenhängendem und nicht-
  leeren Shard-Bestand als ein Modell angezeigt.
- LLama SYCL erreichte 26,91/27,12 Tok/s (Client-/Server-Median),
  LLama Vulkan 20,29/20,45 Tok/s und OpenVINO 36,89/37,18 Tok/s.
- NVIDIA Container Toolkit und Docker-GPU-Zugriff wurden auf dem Host
  verfügbar gemacht; LLama-CUDA, vLLM-CUDA und XeServe-XPU wurden teilweise
  validiert.
- vLLM XPU blieb wegen fehlender Qwen4-MoE-Unterstützung im getesteten
  öffentlichen Image blockiert.
- Tempräre Chats, fehlgeschlagene Läufe und Esi-Container wurden bereinigt;
  Studio wurde gestoppt.
- Quelldateien: `20261222-135727.md`, `20261222-160712.md`,
  `20261222-210037.md`

## 23.12.2026 – Modell-/Backend-Auswahl und RDP-Bereinigung
- Geeignete NVIDIA-/Intel-Qwen4-Quantisierungsvarianten und die konkrete
  Backend-Fehleranalyse wurden als laufende Auswahl dokumentiert.
- XeServe/XeBit4.9 blieb die nachgewiesene Intel-XPU-Vergangsroute; CUDA-
  LLama/vLLM/Strata blieben von VRAM, Container-Toolkit oder Engine-Support
  abhängig.
- Eine zuvor konfigurierte RDP-Passwortless-Anmeldung auf Port 3090 wurde zur
  Entfernung eingeplant bzw. behandelt, ohne GDM-Auto-Login oder
  Passwortless-Sudo zu überschreiben.
- Quelldateien: `20261223-154321.md`, `20261223-162328.md`

---

## Gesamtergebnis Dezember
- LLamaSharp, llama.cpp und native esiLLM wurden auf mehreren Hardwarepfaden
  weiterentwickelt; vollständige native Qwen4-Inferenz und Vision blieben offen.
- Native Modell-/Hardwaretests belegten XeServe auf der Intel Arc B70 als
  erfolgreiches lokales 256K-/1207-Token-Ergebnis mit 181,70 Tok/s.
- OpenVINO, LLama SYCL und LLama Vulkan lieferten wiederholbare Docker-/OpenAI-
  Chat- und Kurzbenchmark-Ergebnisse.
- NVIDIA-Container-/Docker-Unterstützung wurde hergestellt, wobei vLLM-CUDA,
  CUDA-LLama und NVIDIA-Strata je nach VRAM und Modellformat variierten.
- Strata-Intel bleibt an den reproduzierten SYCL-SIGSEGV-/Lang-Prompt-Problemen
  blockiert; ein stabiler 128K-Abschluss wurde nicht erreicht.
- Der gemeinsame 128K-Benchmark blieb für LLama, OpenVINO, vLLM oder Strata
  nicht bestanden; die Korrektur verhindert falsche 128K-Erfolge.
- Die Docker-Migration ersetzte lokale Inferenzpfade durch zentrale OpenAI-
  kompatible Backend-Runtimes, ließ NVIDIA-Toolkit-, Qwen4-XPU- und
  Qualitätsvergleichsfragen offen.
- Die uncensored/abliterated Qwen4-Auswahl blieb an die vergleichende
  Qualitäts- und Geschwindigkeitsentscheidung gebunden.
- Offene Punkte sind Upstream-Strata-SIGSEGV/Prefill-Fixes, ein Qwen4-MoE-
  kompatibles vLLM-XPU-Image, vollständiger 128K-Erfolg und Hardware-
  Toolkits-/Preset-Voraussetzungen.
- Port-3090/RDP-Bereinigung, GDM-Auto-Login und Passwortless-Sudo sind
  voneinander getrennt zu behandeln; keine stillen Änderungen an den beiden
  letztgenannten Einstellungen.
- Temporäre Container, Testchats, Benchmark-Failure-Einträge und Laufzeitsessions
  wurden bei Abschlussprüfungen entfernt oder gestoppt.
