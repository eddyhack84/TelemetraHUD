# Pubblicare Telemetra HUD

Stato a dicembre 2026: la richiesta a **SignPath Foundation è stata respinta** perché il progetto
non ha ancora abbastanza visibilità pubblica (stelle, fork, discussioni esterne). Si può
ripresentare più avanti. Nel frattempo le release escono **non firmate** e vengono distribuite
gratuitamente così:

1. **GitHub Releases**: zip + `SHA256SUMS.txt`, creati da GitHub Actions a ogni tag.
2. **winget**: `winget install eddyhack84.TelemetraHUD`. I file installati da winget non hanno il
   marchio "scaricato da Internet", quindi di norma SmartScreen non mostra l'avviso.
3. **Istruzioni nel README** per sbloccare lo zip e per i casi che restano (UAC "Autore
   sconosciuto", Smart App Control).

## Nuova release

1. Aggiorna `<Version>` in `TelemetraHUD.csproj`, poi commit e push.
2. Crea il tag (deve coincidere con la versione):
   ```powershell
   git tag v0.1.1
   git push origin v0.1.1
   ```
   GitHub Actions compila e pubblica la release (tab *Actions* per seguire la build).
3. Genera i manifest winget della nuova versione:
   ```powershell
   .\tools\winget-manifest.ps1 -Version 0.1.1
   ```
   Lo script scarica lo zip della release, calcola lo SHA256, scrive i file in
   `winget\manifests\e\eddyhack84\TelemetraHUD\0.1.1\` e li valida con `winget validate`.
4. Inviali a winget (sezione successiva).
5. (Consigliato) Invia l'exe a Microsoft come software tuo, così Defender non lo scambia per
   malware: https://www.microsoft.com/wdsi/filesubmission → *Software developer* → allega
   `TelemetraHUD.exe` e spiega che è il tuo progetto open source.

## Inviare il pacchetto a winget

I manifest vanno proposti con una pull request al repository `microsoft/winget-pkgs`. I bot di
Microsoft li validano, installano il pacchetto in una macchina di prova e lo analizzano con
l'antivirus. Poi un moderatore lo approva, di solito in qualche giorno.

**Prima volta (interfaccia web, nessuno strumento da installare):**
1. Apri https://github.com/microsoft/winget-pkgs e premi **Fork**.
2. Nel tuo fork vai su *Add file* → *Upload files*, entra nel percorso
   `manifests/e/eddyhack84/TelemetraHUD/0.1.0/` (scrivilo nel nome del file o crea le cartelle)
   e carica i 4 file `.yaml` di `winget\manifests\e\eddyhack84\TelemetraHUD\0.1.0\`.
3. Fai commit su un nuovo branch e apri la pull request verso `microsoft/winget-pkgs`.
   Compila la checklist del modello della PR.
4. Segui i commenti dei bot: se trovano un problema scrivono cosa correggere.

**Con lo strumento ufficiale (comodo dalla seconda versione in poi):**
```powershell
winget install Microsoft.WingetCreate
wingetcreate submit --token <token GitHub> winget\manifests\e\eddyhack84\TelemetraHUD\0.1.1
```
Il token si crea su GitHub → Settings → Developer settings → Personal access tokens, con il
permesso `public_repo`. In alternativa `wingetcreate update eddyhack84.TelemetraHUD --version 0.1.1
--urls <url dello zip> --submit` fa tutto da solo partendo dalla versione già pubblicata.

**Provare il pacchetto in locale prima dell'invio** (una tantum, da terminale amministratore):
```powershell
winget settings --enable LocalManifestFiles
winget install --manifest winget\manifests\e\eddyhack84\TelemetraHUD\0.1.0
```

Note sul pacchetto:
- È di tipo *zip + portable*: winget estrae lo zip in `%LOCALAPPDATA%\Microsoft\WinGet\Packages`
  e aggiunge la cartella al PATH (`ArchiveBinariesDependOnPath`), perché l'exe ha bisogno delle
  DLL accanto. Si avvia scrivendo `TelemetraHUD` in un nuovo terminale o in *Esegui*.
- Non crea collegamenti nel menu Start. Le impostazioni finiscono in `config.json` nella cartella
  del pacchetto.
- Il nome dello zip contiene `-non-firmato`: va bene, l'URL nel manifest è quello esatto.

## Più visibilità (per ripresentare la domanda a SignPath)

SignPath cerca segnali esterni: stelle e fork su GitHub, contributori, articoli, discussioni
indipendenti (Reddit, forum, YouTube), attività costante. Idee:
- un post con screenshot o un breve video nelle community di hardware, benchmark e sim racing;
- release regolari con note chiare;
- rispondere alle issue.

## Firma con SignPath Foundation (quando ti approveranno)

Il repository è già pronto: licenza MIT, avvisi di terze parti, configurazione in `.signpath/` e
passo di firma nel workflow, che resta saltato finché le variabili non sono impostate.
SignPath chiede anche: MFA su GitHub e SignPath, approvazione manuale di ogni firma, nessuna
funzione per aggirare le protezioni del sistema.

1. Ripresenta la domanda su https://signpath.org/apply.
2. Se accettano, su SignPath.io: collega GitHub come *trusted build system*, crea il progetto con
   `.signpath/artifact-configuration.xml`, crea una signing policy con approvazione manuale
   (es. `release-signing`) e genera un API token.
3. Sul repository GitHub, in Settings → Secrets and variables → Actions:
   - **Secret**: `SIGNPATH_API_TOKEN`
   - **Variables**: `SIGNPATH_ORGANIZATION_ID`, `SIGNPATH_PROJECT_SLUG`,
     `SIGNPATH_SIGNING_POLICY_SLUG`, `SIGNPATH_ARTIFACT_CONFIGURATION_SLUG`
4. Rimetti nel README la sezione "Code signing policy" richiesta da SignPath:
   ```markdown
   ## Code signing policy

   Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by
   [SignPath Foundation](https://signpath.org).

   - Committers and reviewers: [membri del repository](../../graphs/contributors)
   - Approvers: il proprietario del repository
   ```
5. A ogni tag la build si ferma in attesa: approva la firma su SignPath.io entro un'ora. La
   release conterrà `TelemetraHUD-<versione>-win-x64.zip` firmato (senza `-non-firmato`), e
   `tools\winget-manifest.ps1` sceglierà automaticamente quello.

Con l'exe firmato Smart App Control lo lascia partire e SmartScreen smette di avvisare man mano che
il certificato accumula reputazione.
