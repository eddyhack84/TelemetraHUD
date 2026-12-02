# Telemetra HUD

Overlay di telemetria in tempo reale per Windows 10/11 (gaming e benchmark): FPS, 1%/0.1% low,
frametime, GPU, CPU, RAM e ventole in un **unico processo leggero**, **senza iniezione di DLL**.

## Download

**Con winget (consigliato):**

```powershell
winget install eddyhack84.TelemetraHUD
```

Poi avvialo scrivendo `TelemetraHUD` in un nuovo terminale o in *Esegui* (`Win+R`).
Si aggiorna con `winget upgrade eddyhack84.TelemetraHUD`.

**Oppure con lo zip:** scaricalo dalla pagina **Releases**, poi **prima di estrarlo**:
clic destro sullo zip → *Proprietà* → spunta **Sblocca** → *OK* (in PowerShell:
`Unblock-File .\TelemetraHUD-*.zip`). Estrailo e avvia `TelemetraHUD.exe`.

L'app chiede i privilegi di amministratore. Per le temperature CPU e le ventole della scheda madre
installa anche il driver PawnIO: `winget install namazso.PawnIO`.

### Perché Windows mostra un avviso

Telemetra HUD per ora **non è firmato digitalmente**: un certificato di firma del codice è a
pagamento e il progetto è gratuito. Di conseguenza:

- **"Windows ha protetto il PC"** (SmartScreen) compare se avvii un exe estratto da uno zip
  scaricato col browser. Con winget, o sbloccando lo zip come sopra, non compare. Se compare:
  *Ulteriori informazioni* → *Esegui comunque*.
- Il controllo dell'account utente (UAC) mostra **"Autore: sconosciuto"**: è normale per un
  programma non firmato che chiede l'amministratore.
- Con **Smart App Control** attivo l'avvio viene bloccato: vedi
  [la sezione dedicata](#smart-app-control--criterio-di-controllo-dellapplicazione).

Ogni release è compilata da GitHub Actions a partire da questo repository
([workflow](.github/workflows/release.yml)). Accanto allo zip c'è `SHA256SUMS.txt`: puoi
confrontarlo con `Get-FileHash .\TelemetraHUD-*.zip`.

## Privacy

This program will not transfer any information to other networked systems unless specifically
requested by the user or the person installing or operating it.

Telemetra HUD non usa la rete. Legge i sensori del PC in locale e salva le impostazioni in
`config.json` accanto all'eseguibile, oppure in `%APPDATA%\TelemetraHUD`.

## Modifiche al sistema

Telemetra HUD non modifica il sistema, con un'unica eccezione che chiede sempre conferma esplicita:
le **curve delle ventole**. Le scrive nel firmware (notebook ASUS) oppure pilota le ventole
via software, e solo dopo che l'utente preme *Applica alle ventole*. *Ripristina fabbrica* annulla
tutto, e alla chiusura le ventole tornano al controllo automatico. Per disinstallare basta chiudere
l'app e cancellare la cartella; se hai creato l'attività pianificata di avvio automatico, rimuovila
con `schtasks /Delete /TN "TelemetraHUD" /F`.

## Stack scelto: C# .NET 8 + WPF + LibreHardwareMonitorLib + ETW (TraceEvent)

| Criterio | C# .NET 8 / WPF (scelto) | C++20 / DX11 / ImGui |
|---|---|---|
| Sensori multi-vendor | LibreHardwareMonitorLib è .NET: integrazione diretta nello stesso processo | Serve un wrapper/host CLR per LHM, oppure riscrivere NVAPI+ADLX+IGCL+SuperIO |
| FPS anti-cheat safe | ETW in-process con TraceEvent (stessi provider di PresentMon) | ETW nativo: equivalente ma più codice |
| Prestazioni | Rendering retained-mode a 2 Hz, molto sotto l'1% di CPU | Leggermente più leggero, ma con un loop DX11 continuo |
| Build | Un solo `dotnet publish`, niente toolchain C++ | vcpkg/CMake + SDK di più vendor |

Con un overlay che si aggiorna ogni 500-1000 ms il vantaggio di C++ sulla velocità di rendering
non si nota. Pesa invece la necessità di avere LHM nello stesso processo.

## Architettura

```
TelemetraHUD.exe  (un processo, 3 thread di lavoro)
├─ Thread UI (WPF Dispatcher)
│   ├─ DispatcherTimer (UpdateIntervalMs)  → HudComposer → HudRenderer → OverlayWindow
│   ├─ TrayController (NotifyIcon)         → SettingsWindow
│   └─ GlobalHotkeys (RegisterHotKey, finestra message-only)
├─ Thread "Telemetra.Sensors"  → HardwareSensorHub (LibreHardwareMonitorLib) → SensorSnapshot
└─ Thread "Telemetra.ETW"      → EtwPresentCapture (DXGI / D3D9 / DxgKrnl)  → FrameMetrics
```

```
C:\TelemetraHUD
├─ TelemetraHUD.csproj         dipendenze e opzioni di build
├─ app.manifest                requireAdministrator, DPI PerMonitorV2
├─ App.xaml / App.xaml.cs      bootstrap, istanza singola, tick, hotkey, ciclo di vita
├─ build.ps1                   publish fd / sc / single
├─ Core\
│   ├─ HudSettings.cs          modello di config.json
│   ├─ SettingsStore.cs        caricamento/salvataggio atomico
│   ├─ GlobalHotkeys.cs        hotkey globali
│   ├─ Win32.cs                P/Invoke (stili finestra, foreground, memoria)
│   └─ AppLog.cs               log su %LOCALAPPDATA%\TelemetraHUD
├─ Sensors\
│   ├─ SensorSnapshot.cs       DTO immutabili, catalogo sensori, unità di misura
│   ├─ HardwareSensorHub.cs    acquisizione multi-vendor, sensori personalizzati, catalogo
│   └─ AsusFanReader.cs        ventole dei notebook ASUS via ACPI ATK (WMI)
├─ Frames\
│   ├─ EtwPresentCapture.cs    sessione ETW, tracker per processo, ring buffer
│   └─ FrameMetrics.cs         FPS, avg, 1%/0.1% low, frametime
├─ Overlay\
│   ├─ OverlayWindow.cs        finestra trasparente, topmost, click-through
│   ├─ HudComposer.cs          dati → righe (per layout)
│   ├─ HudRenderer.cs          righe → controlli WPF (riuso, niente ricostruzioni)
│   ├─ HudVisuals.cs           barre sottili, grafico frametime, barre per-core
│   ├─ HudPalette.cs           pennelli dal tema
│   ├─ HudModel.cs             HudRow / HudCell
│   ├─ DashboardRenderer.cs    layout Dashboard: card/widget e timer di animazione
│   ├─ DashboardVisuals.cs     ventola animata, indicatore circolare, grafico storico
│   └─ MetricHistory.cs        storico a finestra mobile per i grafici
└─ UI\
    ├─ SettingsWindow.cs       pannello impostazioni
    ├─ SensorPickerWindow.cs   selettore di tutti i sensori rilevati
    └─ TrayController.cs       icona e menu della tray
```

## Compilazione ed esecuzione

1. **Installa il .NET 8 SDK.** Il solo runtime non basta per compilare:
   ```powershell
   winget install Microsoft.DotNet.SDK.8
   ```
2. **(Consigliato) Installa il driver PawnIO**: `winget install namazso.PawnIO`
   (oppure da <https://pawnio.eu>). LibreHardwareMonitorLib 0.9.6, la versione usata, richiede
   PawnIO e non include più WinRing0. Le versioni recenti di
   LibreHardwareMonitor lo usano per leggere MSR/SMN/Super I/O: temperature CPU, package power
   e ventole della scheda madre. Le GPU funzionano anche senza. Controlla le note di rilascio
   della versione di LibreHardwareMonitorLib risolta dal restore. Le versioni vecchie usano
   WinRing0, che Microsoft Defender segnala come driver vulnerabile.
3. **Compila:**
   ```powershell
   cd C:\TelemetraHUD
   .\build.ps1            # framework-dependent  → publish\fd\TelemetraHUD.exe
   .\build.ps1 -Mode sc   # self-contained       → publish\sc\TelemetraHUD.exe
   ```
   In alternativa, per lo sviluppo: `dotnet build -c Debug`.
4. **Avvia** `TelemetraHUD.exe`. Il manifest chiede l'elevazione (UAC). `dotnet run` da un
   terminale non elevato fallisce: apri il terminale come amministratore.
5. Avvia un gioco in **finestra o borderless** (o fullscreen DXGI moderno). L'overlay segue
   automaticamente il processo in primo piano.

### Avvio automatico con privilegi admin
Con `requireAdministrator` la chiave `Run` del registro non funziona. Usa l'Utilità di pianificazione:
```powershell
schtasks /Create /TN "TelemetraHUD" /SC ONLOGON /RL HIGHEST /TR "\"C:\TelemetraHUD\publish\fd\TelemetraHUD.exe\""
```

## Controlli

| Azione | Default |
|---|---|
| Mostra/nascondi overlay | `F10` |
| Sblocca trascinamento col mouse (la posizione viene salvata all'uscita) | `F11` |
| Azzera statistiche FPS (inizio benchmark) | `Ctrl+F9` |
| Cambia layout (compatto → orizzontale → dettagliato → dashboard) | `Ctrl+F10` |
| Zoom + / − | `Ctrl+Alt+più` / `Ctrl+Alt+meno` |
| Opacità + / − (tieni premuto per un cambio graduale) | `Ctrl+Alt+PagSu` / `Ctrl+Alt+PagGiù` |
| Impostazioni | doppio clic sull'icona nella tray |

Le preferenze si salvano in `config.json` accanto all'exe, oppure in `%APPDATA%\TelemetraHUD` se
la cartella non è scrivibile.

## Dashboard grafica e personalizzazione

Il layout **Dashboard** (Impostazioni → Layout, menu tray → Layout, oppure `Ctrl+F10`) mostra
l'hardware come una colonna di widget:

| Widget | Contenuto |
|---|---|
| FPS | Numero grande, avg / 1% / 0.1% low, frametime, grafico frametime, processo e API |
| CPU / GPU | Indicatori circolari per carico, temperatura, hotspot (GPU) e consumo, colorati secondo le soglie; clock sotto |
| Ventole | Ventole disegnate che girano più veloci quando aumentano gli RPM reali; RPM, % PWM, colore per regime (ferma / normale / alta / massima) |
| Memoria | Barre RAM e VRAM |
| Andamento | Grafici storici (default 60 s) di temperatura, carico e consumo, CPU e GPU sovrapposte |
| Carico per core | Istogramma del carico di ogni core fisico |
| Sensori personalizzati | I sensori scelti dall'utente, con valore e mini grafico |

Personalizzazione, tutta da **Impostazioni**:
- **Widget**: spunta quelli da vedere e cambia l'ordine con ▲ ▼. Le "Metriche visibili" valgono
  anche dentro i widget: ad esempio, togliendo "GPU Hotspot" sparisce il suo indicatore.
- **Sensori personalizzati**: "Aggiungi / scegli sensori…" apre l'elenco di **tutti** i sensori
  rilevati, con ricerca, filtro per tipo e valori in tempo reale. Ogni sensore scelto può avere
  un'etichetta propria e compare in tutti i layout.
- **Sorgenti hardware**: ventole ASUS, dischi (temperature SSD/HDD), rete (velocità), moduli RAM.
  Dischi, rete e RAM sono spenti di default: attivali, premi *Applica* e poi scegli i sensori.
- **Animazioni**: si possono disattivare e regolare la fluidità (10-60 fps) e la durata dei grafici.
  Se la colonna non entra nello schermo, i widget passano in una seconda colonna.

**Moduli separati.** Ogni widget della Dashboard può uscire dalla colonna e diventare un modulo a
sé, da mettere in qualsiasi punto dello schermo (ad esempio le ventole in basso a destra e la GPU in
alto). Si stacca con la spunta *modulo separato* nella lista dei widget, con *Separa tutti i widget*,
oppure trascinando: premi `F11` e fai **doppio clic** sul widget nella colonna, che si stacca nel
punto del clic. Sempre con `F11` attivo, ogni modulo si trascina da solo, la rotellina sopra un
modulo ne cambia lo zoom e il doppio clic lo riporta nella colonna. Posizioni e zoom si salvano da
soli. *Riunisci tutti nella colonna* rimette tutto com'era.

**Colori per widget.** Il pulsante *Colori…* accanto a ogni widget apre i suoi colori: titolo e
valore principale, valori, etichette, sfondo del riquadro con la sua opacità e, dove servono,
colore CPU, GPU, ventole o grafico frametime. Un campo vuoto usa il colore del tema (↺ lo
svuota), e *Usa i colori del tema* azzera tutto il widget. Il pallino in *Colori… ●* indica un
widget con colori personalizzati.

**Zoom, opacità e posizione** (Impostazioni → *Posizione, zoom e opacità*, in cima): gli slider di
zoom (50-250%), **opacità overlay** (10-100%, testo compreso) e **opacità sfondo** (0-100%, solo il
riquadro dietro ai valori) agiscono subito sull'overlay. Gli slider vanno a passi dell'1%, i pulsanti
− / + a passi del 5%, e ogni cambio di opacità ha una breve dissolvenza. "Sposta overlay con il
mouse" lo sblocca: lo trascini dove vuoi; sopra l'overlay la rotellina cambia lo zoom,
`Shift`+rotellina l'opacità e `Ctrl`+rotellina l'opacità dello sfondo. La posizione si salva quando
premi di nuovo il pulsante o chiudi la finestra. Con "Apri questa finestra all'avvio" le impostazioni
compaiono a ogni avvio, così sistemi tutto prima di giocare. In gioco: `F11` per spostare,
`Ctrl+Alt+più` / `Ctrl+Alt+meno` per lo zoom, `Ctrl+Alt+PagSu` / `Ctrl+Alt+PagGiù` per l'opacità
(tenendo premuto cambia in modo graduale, da 10% a 100% in poco più di un secondo).

**Velocità delle ventole.** La ventola disegnata gira con un rapporto fisso rispetto a quella vera,
indicato nel titolo del widget (es. "velocità reale ÷ 65" a 30 fps): il doppio degli RPM fa girare il
disegno esattamente al doppio. Il rapporto serve perché a 2000-6000 rpm reali, a 30 fps, l'occhio
vedrebbe le pale ferme o girare al contrario. Ogni 30 s il log riporta, per ogni ventola, la velocità
attesa e quella realmente disegnata. `tools\verify-fans.ps1` la misura dall'esterno sui pixel dello
schermo e la confronta con gli RPM letti dal firmware (`-Reference` collauda il metodo).

**Stile di ogni widget.** Per ogni widget scegli *Grafica* (indicatori circolari, ventole animate,
grafici), *Compatta* (barre orizzontali e icone piccole) o *Solo testo* (solo i valori in tempo
reale: per esempio le ventole come "CPU Fan 2900 rpm" senza disegno). Puoi anche nascondere il
titolo e singole parti: grafico frametime, barra delle ventole, grafici di temperatura, carico o
consumo.

**Colori.** Ci sono 8 temi pronti (Notte, ROG rosso, Cyber neon, Matrix verde, Ambra, Ghiaccio,
Chiaro, Monocromatico). Un clic sul quadratino di un colore apre il selettore di Windows. Puoi
cambiare separatamente i colori di CPU, GPU, ventole, sfondo e opacità delle card, testo, accento
e soglie.

## Compatibilità hardware

| Cosa | Come | Dove funziona |
|---|---|---|
| CPU (carico, temperatura, clock, consumo, Vcore) | LibreHardwareMonitor (MSR/SMN) | Intel e AMD, desktop e notebook. Temperature solo da admin + PawnIO |
| GPU (carico, temperature, clock, consumo, VRAM, ventola) | NVAPI, ADL, IGCL, contatori D3D | NVIDIA, AMD, Intel Arc e integrate |
| RAM | API di Windows (+ moduli DIMM opzionali via LHM) | Qualsiasi PC |
| Ventole: lettura | Super I/O, controller USB, GPU, firmware ASUS | Desktop con chip Super I/O supportato, schede video, AIO/hub USB, notebook ASUS |
| Ventole: curve | Firmware ASUS (ATKACPI) oppure controllo software LHM | Notebook ASUS ROG/TUF; desktop con Super I/O pilotabile; schede video; Corsair, NZXT e altri controller USB |
| FPS | ETW (stessi provider di PresentMon) | Qualsiasi gioco DirectX/Vulkan/OpenGL su Windows 10/11 |

Molti notebook di altri marchi (Dell, HP, Lenovo, MSI...) gestiscono le ventole con un controller
proprietario non accessibile. Lì Telemetra mostra i dati ma non può cambiare le curve.

## Curve ventole

**Controllo software (qualsiasi PC compatibile).** Per ogni ventola pilotabile spunti *Controlla
questa ventola*, scegli la temperatura di riferimento (CPU, GPU, la più alta delle due o qualsiasi
sensore) e disegni la curva. Telemetra aggiorna la velocità più volte al secondo, anche a overlay
nascosto. Le regole di sicurezza:
- la velocità sale subito e scende al massimo di 2%/s;
- se la temperatura non è leggibile, la ventola torna al BIOS;
- c'è una curva minima generica (100% oltre 95 °C);
- alla chiusura, e anche in caso di crash, tutte le ventole tornano al controllo automatico.

**Notebook ASUS ROG/TUF.** Menu tray → *Curve ventole…*, oppure Impostazioni →
*Apri editor curve ventole…*. Per CPU, GPU e ventola centrale c'è un grafico con 8 punti
(temperatura → velocità %) da trascinare con il mouse. Sul grafico vedi la curva Bilanciata di
fabbrica (tratteggiata), la temperatura attuale e la velocità che la curva chiede in quel momento.
I preset Silenziosa / Bilanciata / Turbo si caricano dal firmware.
- Le curve vengono scritte nel firmware tramite il driver ACPI `ATKACPI`, lo stesso usato da
  Armoury Crate e G-Helper. Nulla cambia finché non premi **Applica alle ventole**.
- **Limite di sicurezza**, attivo di default: nessun punto scende sotto la curva *Silenziosa* di
  fabbrica ASUS (zona rossa). Disattivarlo richiede una conferma.
- **Ripristina fabbrica** reimposta la modalità termica scelta, che riporta le curve di serie. È
  anche l'opzione predefinita alla chiusura dell'app.
- Armoury Crate e `Fn+F5` riscrivono le loro curve quando cambi modalità. "Riapplica ogni minuto"
  le rimette, oppure gestisci le ventole da un solo programma.
- Verificato su G634JZR: il firmware accetta le curve (esito 1) e gli RPM cambiano in circa 3 s.
  Il ripristino della modalità Bilanciata riporta le curve di serie.

Le animazioni girano solo con la Dashboard visibile e si fermano da sole quando nulla si muove.
Misurato con 3 ventole in rotazione a 30 fps: circa 0,3% della CPU totale.

**Ventole dei notebook ASUS.** Su ROG/TUF le ventole non sono collegate al Super I/O, quindi
LibreHardwareMonitor non le vede. Telemetra le legge dal firmware tramite l'interfaccia ACPI ATK
(WMI `AsusAtkWmi_WMNB`, la stessa usata da Armoury Crate e G-Helper), in sola lettura.
Su PC non ASUS questa sorgente si disattiva da sola.

## Come vengono misurati gli FPS
- Una sessione ETW real-time riceve gli eventi `Present` di **tutti** i processi, con un filtro
  per Event ID applicato dal kernel. Non tocca il gioco: nessun hook, nessuna DLL, nessuna lettura
  della sua memoria.
- **FPS** = frame presentati nell'ultimo secondo. **Avg** = media sulla finestra statistica
  (default 30 s). **1% / 0.1% low** = media dell'1% / 0,1% dei frame più lenti, convertita in FPS.
  Lo 0.1% è significativo solo con almeno ~1000 frame nella finestra.
- Il valore misurato è il present rate dell'applicazione (`MsBetweenPresents` di PresentMon).
  Con Frame Generation (DLSS FG / AFMF) i frame generati dal driver possono non comparire.

## Stato di verifica (build 0.1.0)

Verificato su ASUS G634JZR (i9-14900HX, RTX 4080 Laptop + Intel UHD, Windows 11):

| Verifica | Esito |
|---|---|
| Build Release (`dotnet build` / `build.ps1`) | 0 errori, 0 avvisi |
| Statistiche FPS (`FrameMath`): costante, stutter, eventi fuori ordine, finestra mobile | 5/5 test superati |
| Avvio, tray, rendering dei 3 layout (prova senza admin) | OK |
| Scelta automatica della dGPU (RTX 4080 al posto della iGPU) | OK |
| Sensori GPU: core, hotspot, memory junction, clock, power, VRAM | OK |
| Raggruppamento per-core su CPU ibrida (8P+HT, 16E → 24 core) | OK |
| CPU | ~0,1% (media su 10 s, overlay visibile, refresh 500 ms) |
| Memoria | ~82 MB privata, heap .NET ~6 MB |
| Cattura FPS via ETW (admin): finestra D3D9Ex animata in primo piano → 240 FPS, 4,2 ms, 1%/0,1% low | OK |
| Temperature CPU con PawnIO 2.2.0 (admin): Package, Core Max/Average, 8 P-core + 16 E-core | OK |
| Dashboard: 6 widget, ventole ASUS animate (CPU/GPU/Mid ~2500-3100 rpm), grafici storici | OK |
| Sensori personalizzati (temperatura package, Vcore, tensione GPU; ID inesistente → "n/d") | OK |
| Finestra impostazioni e selettore sensori | compilati, **da provare a mano** |
| Curve ASUS via ATKACPI: lettura, scrittura (esito 1, RPM cambiati in ~3 s), ripristino modalità | OK (test diretto sul firmware) |
| Editor curve, controllo software LHM, stili widget, temi e selettore colori, zoom/posizione dal vivo | compilati (0 errori, 0 avvisi), **da provare a mano** (build bloccate da Smart App Control) |
| Avvio di `TelemetraHUD.exe` con Smart App Control attivo | Bloccato (exe e DLL non firmati, anche tramite `dotnet TelemetraHUD.dll`) |

La memoria è contenuta grazie al rendering WPF in modalità software (`RenderMode.SoftwareOnly`).
In questo modo i driver D3D non vengono caricati nel processo, e su sistemi ibridi valevano
~140 MB.

## Smart App Control / "criterio di controllo dell'applicazione"
Se Windows blocca l'avvio con *"Un criterio di controllo dell'applicazione ha bloccato il file"*,
è attivo **Smart App Control**, che blocca gli eseguibili non firmati e senza reputazione.
Le release di Telemetra HUD per ora non sono firmate, e Smart App Control blocca anche le DLL non
firmate: avviarle con `dotnet TelemetraHUD.dll` non aggira il blocco. Soluzioni:
1. Usare Telemetra HUD su un PC senza Smart App Control: è spento su quasi tutti i PC aggiornati
   da Windows 10 o dove è stato disattivato.
2. Disattivare Smart App Control (Sicurezza di Windows → Controllo app e browser). **Attenzione:**
   nelle versioni meno recenti di Windows 11, una volta disattivato non si può riattivare senza
   reinstallare Windows. Controlla che nella pagina ci sia l'interruttore per riattivarlo.
3. Aspettare una release firmata.

## Limiti noti
- **Fullscreen esclusivo legacy** (alcuni titoli D3D9/D3D11 vecchi): nessuna finestra esterna può
  stare sopra senza iniezione. Usa la modalità borderless.
- **Anti-cheat**: l'overlay non interagisce con il gioco. Alcuni anti-cheat kernel (es. Vanguard)
  bloccano però certi driver per la lettura dei sensori. In quel caso le temperature CPU e le
  ventole della scheda madre restano vuote, mentre GPU e FPS continuano a funzionare.
- **I nomi dei sensori cambiano per vendor e modello.** `HardwareSensorHub` usa liste di fallback.
  Se una metrica manca, apri `sensors.txt` (menu tray → *Apri cartella log / sensori*) e aggiungi
  il nome alla lista di priorità corrispondente.
- Intel Arc: la copertura di hotspot e ventole dipende dalla versione di LibreHardwareMonitorLib.
