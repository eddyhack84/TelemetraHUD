# Pubblicare Telemetra HUD e firmarlo gratis con SignPath Foundation

SignPath Foundation firma gratuitamente i progetti open source. Il certificato è intestato a
"SignPath Foundation", che comparirà come editore dell'app. In cambio il codice deve essere
pubblico e ogni build firmata deve essere compilata da GitHub Actions a partire dal repository.
Il repository è già preparato: licenza MIT, avvisi di terze parti, pipeline in
`.github/workflows/release.yml`, configurazione di firma in `.signpath/`, sezioni
"Code signing policy" e "Privacy" nel README.

## Cosa chiede SignPath Foundation (in sintesi, da signpath.org/terms)

- Licenza open source approvata OSI per tutto il progetto, nessun componente proprietario. Le DLL
  Microsoft non open source del pacchetto ETW sono già escluse dalla build.
- Progetto **mantenuto** e **già pubblicato** nella forma da firmare, con le funzioni descritte
  nella pagina di download.
- Autenticazione a due fattori (MFA) su GitHub e su SignPath per tutti i membri.
- Ogni firma va approvata a mano da un membro del team.
- Nessuna funzione per aggirare le protezioni del sistema. Le modifiche al sistema (curve
  ventole) vanno annunciate con avvisi: già fatto.
- L'accettazione non è garantita e i tempi di revisione non sono dichiarati.

## Passi

### 1. Strumenti e account
1. Installa Git: `winget install Git.Git` (poi riapri il terminale).
2. Crea un account su https://github.com (se non ce l'hai) e **attiva l'autenticazione a due
   fattori** (Settings → Password and authentication).

### 2. Pubblica il codice
1. Su GitHub crea un repository **pubblico** vuoto, ad esempio `TelemetraHUD`.
2. Nella cartella del progetto:
   ```powershell
   cd C:\TelemetraHUD
   git init -b main
   git add .
   git commit -m "Telemetra HUD 0.1.0"
   git remote add origin https://github.com/<tuo-utente>/TelemetraHUD.git
   git push -u origin main
   ```
   `config.json`, `bin`, `obj` e `publish` sono esclusi da `.gitignore`. Prima del push controlla
   con `git status` che non ci siano file personali.

### 3. Prima release (non firmata)
```powershell
git tag v0.1.0
git push origin v0.1.0
```
GitHub Actions compila e crea la release con `TelemetraHUD-0.1.0-win-x64-non-firmato.zip`
(tab *Actions* per seguire la build, tab *Releases* per il risultato). Questa release serve
come "progetto già pubblicato" per SignPath. Sul tuo PC Smart App Control la bloccherà ancora.

### 4. Richiesta a SignPath Foundation
1. Vai su https://signpath.org/apply e compila la richiesta con il link al repository.
2. Se accettano, ti creano un'organizzazione su SignPath.io. Lì:
   - collega GitHub come *trusted build system*;
   - crea il progetto e incolla `.signpath/artifact-configuration.xml` come artifact configuration,
     verificandone la sintassi con la loro documentazione;
   - crea una signing policy di rilascio (ad esempio `release-signing`) con approvazione manuale;
   - genera un API token.
3. Sul repository GitHub, in Settings → Secrets and variables → Actions:
   - **Secret**: `SIGNPATH_API_TOKEN`
   - **Variables**: `SIGNPATH_ORGANIZATION_ID`, `SIGNPATH_PROJECT_SLUG`,
     `SIGNPATH_SIGNING_POLICY_SLUG`, `SIGNPATH_ARTIFACT_CONFIGURATION_SLUG`

### 5. Release firmata
```powershell
git tag v0.1.1
git push origin v0.1.1
```
La build si ferma in attesa: approva la richiesta di firma su SignPath.io (hai un'ora). La release
conterrà `TelemetraHUD-0.1.1-win-x64.zip` con `TelemetraHUD.exe` e `TelemetraHUD.dll` firmati.
Scaricalo, estrailo e avvialo.

## Note

- Smart App Control lascia partire le app firmate con un certificato valido di un'autorità
  riconosciuta, che è il caso dei certificati SignPath Foundation. Il primo avvio dirà comunque
  se funziona davvero sul tuo PC. SmartScreen può mostrare un avviso finché il file non ha
  accumulato reputazione.
- Ogni nuova versione: aggiorna `<Version>` in `TelemetraHUD.csproj` (è anche il numero del tag),
  fai commit e push, crea il tag.
- Nel frattempo puoi provare l'app su un PC **senza** Smart App Control (quasi tutti quelli
  aggiornati da Windows 10) con lo zip non firmato della release, oppure con
  `publish\TelemetraHUD-portable.zip`.
