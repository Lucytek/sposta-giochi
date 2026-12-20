<p align="center">
  <img src="docs/screenshot/icona.png" alt="Icona di Sposta giochi" width="180">
</p>

<h1 align="center">Sposta giochi</h1>

<p align="center">
  Sposta i giochi installati da un disco all'altro senza riscaricarli: copia i file e aggiorna il launcher da solo, con pulizia, consigli e "Annulla" per ogni spostamento
</p>

<p align="center">
  <a href="https://github.com/Lucytek/sposta-giochi/releases/latest"><img src="https://img.shields.io/github/v/release/Lucytek/sposta-giochi?label=Scarica&include_prereleases&logo=github" alt="Scarica"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6?logo=windows" alt="Windows 10 e 11">
  <img src="https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?logo=dotnet" alt=".NET Framework 4.8">
  <a href="LICENSE"><img src="https://img.shields.io/badge/licenza-MIT-green" alt="Licenza MIT"></a>
</p>

<p align="center">
  <a href="#cosa-fa">Cosa fa</a> ·
  <a href="#scaricarlo">Scaricarlo</a> ·
  <a href="#come-sposta-i-giochi">Come sposta i giochi</a> ·
  <a href="#sicurezza">Sicurezza</a> ·
  <a href="#compilarlo-dal-codice">Compilarlo</a> ·
  <a href="#segnalare-un-problema">Segnalare un problema</a> ·
  <a href="#licenza">Licenza</a> ·
  <a href="#english">🇬🇧 English</a>
</p>

![Pagina Giochi](docs/screenshot/giochi.png)

> ⚠️ **Versione di prova (beta).** Funziona e ha molti controlli di sicurezza, ma è giovane: per i primi spostamenti prova con un gioco piccolo.

## Cosa fa

Hai un SSD pieno e un disco grande mezzo vuoto? Con il launcher dovresti disinstallare il gioco e riscaricarne decine di GB. Sposta giochi **copia i file da un disco all'altro** e **aggiorna il launcher da solo**, così il gioco si avvia subito dal nuovo posto.

- **Trova da solo i giochi** di Steam, Epic Games, GOG, Ubisoft Connect, EA app, Battle.net, Rockstar Games, Riot Games, Amazon Games, HoYoPlay, itch.io e Xbox. Puoi anche aggiungere a mano qualsiasi altro gioco.
- **Libera spazio:** spunta i giochi e vedi subito quanto spazio si libera su un disco e quanto ne occupi sull'altro.
- **Pulizia:** trova download interrotti, cache degli shader dei giochi che non apri da più di un mese, rapporti di errore e cartelle rimaste di giochi disinstallati. Non tocca mai salvataggi, mod o file di Windows.
- **Consigli:** i giochi che usi spesso vanno sul disco più veloce, quelli fermi da mesi su quello più lento.
- **Cronologia con "Annulla":** ogni spostamento si può riportare indietro.

| Libera spazio | Consigli | Pulizia |
|---|---|---|
| ![Libera spazio](docs/screenshot/libera-spazio.png) | ![Consigli](docs/screenshot/consigli.png) | ![Pulizia](docs/screenshot/pulizia.png) |

*Gli screenshot usano giochi e dischi inventati, solo di esempio.*

## Scaricarlo

1. Vai nella pagina [**Releases**](https://github.com/Lucytek/sposta-giochi/releases/latest) e scarica `SpostaGiochi.exe`.
2. Fai doppio clic. **Non serve installarlo**: Windows 10 e 11 hanno già tutto quello che serve (.NET Framework 4.8).
3. Al primo avvio Windows potrebbe dire *"Windows ha protetto il PC"*: il programma non ha una firma digitale a pagamento. Clicca **Ulteriori informazioni → Esegui comunque**.

## Come sposta i giochi

| Launcher | Come lo sposto |
|---|---|
| Steam, GOG, Ubisoft Connect, Epic Games (launcher classico) | Sposto la cartella e aggiorno il launcher: per lui il gioco è nel nuovo posto. |
| Epic Games (nuovo launcher), EA app, Battle.net, Rockstar, Riot, Amazon, HoYoPlay, itch.io | Il launcher non permette di cambiare la cartella dall'esterno: sposto i file e nel vecchio percorso lascio un **collegamento** (junction NTFS) che porta alla nuova cartella. Il launcher continua a trovarlo lì. |
| Xbox / Game Pass | Cartelle protette da Windows: si spostano solo dall'app Xbox (Gestisci → File → Sposta). |

Se un gioco viene spostato con un collegamento, **il disco di arrivo deve restare collegato** e il collegamento nel vecchio percorso **non va cancellato**.

## Sicurezza

- Prima di spostare controllo spazio libero, formato del disco e che il gioco e il suo launcher siano chiusi (il launcher posso chiuderlo io).
- Dopo la copia, se vuoi, **rileggo ogni file** e lo confronto con l'originale prima di cancellare il vecchio.
- Posso **tenere la vecchia cartella** finché il gioco non parte dal nuovo posto, e creare un **punto di ripristino** di Windows.
- Ogni modifica a launcher e registro viene annotata, così **"Annulla" rimette tutto com'era**.
- La Pulizia manda nel **Cestino** le cartelle dei giochi disinstallati e lascia stare quelle con mod o salvataggi.

## Compilarlo dal codice

Serve il [.NET SDK](https://dotnet.microsoft.com/download) (8 o più recente) su Windows.

```powershell
dotnet build SpostaGiochi\SpostaGiochi.csproj -c Release -o bin
dotnet build Tests\Tests.csproj -c Release -o bin-test
bin-test\SpostaGiochi.Test.exe
```

I test usano solo cartelle di prova temporanee: non toccano i giochi installati.

### Struttura del codice

`Core/` contiene la logica, `SpostaGiochi/` l'interfaccia WPF, `Tests/` le prove automatiche.

| File | Ruolo |
|---|---|
| `Core/Models.cs` | Giochi, dischi, impostazioni e le altre classi dei dati |
| `Core/Scanners.cs`, `OtherLaunchers.cs`, `Vdf.cs` | Ricerca dei giochi installati, launcher per launcher |
| `Core/Checks.cs` | Controlli prima dello spostamento |
| `Core/Mover*.cs` | Spostamento: fasi e ritorno indietro (`Mover.cs`), copia (`.Copy`), launcher (`.Launchers`), "Annulla" (`.Undo`) |
| `Core/FastCopy.cs` | Copia veloce e impronta dei file |
| `Core/RegistryFix.cs`, `Shortcuts.cs` | Percorsi nel registro di Windows e nei collegamenti del desktop |
| `Core/SystemUtil*.cs`, `PathUtil.cs` | Processi, file, dischi e percorsi |
| `Core/Cleaner.cs`, `Advisor.cs` | Pulizia e consigli |
| `Core/Store.cs` | Impostazioni, cronologia e copie di sicurezza salvate |
| `SpostaGiochi/MainWindow.cs` | Finestra principale; ogni pagina o gruppo di funzioni ha il suo file `MainWindow.*.cs` |
| `SpostaGiochi/MoveView.cs`, `DeleteView.cs` | Avanzamento dello spostamento e dell'eliminazione |
| `SpostaGiochi/Ui.cs` | Colori e pezzi comuni dell'interfaccia |
| `Tests/Program*.cs` | Prove su cartelle temporanee |

## Segnalare un problema

Apri una [segnalazione](https://github.com/Lucytek/sposta-giochi/issues) scrivendo launcher, gioco, versione di Windows e cosa è successo. Gli errori imprevisti sono salvati in `%APPDATA%\SpostaGiochi\errori.txt`: allegalo se c'è.

## Licenza

[MIT](LICENSE) © 2026 Lucytek. Il programma è fornito "così com'è", senza garanzie.

Sposta giochi non è collegato né approvato da Valve, Epic Games, GOG, Ubisoft, Electronic Arts, Blizzard, Rockstar Games, Riot Games, Amazon, HoYoverse, itch.io o Microsoft. I nomi citati appartengono ai rispettivi proprietari.

---

<a name="english"></a>
## English

**Move installed games between drives without downloading them again.** For Windows 10 and 11. The interface is in Italian.

- **Finds your games** from Steam, Epic Games, GOG, Ubisoft Connect, EA app, Battle.net, Rockstar Games, Riot Games, Amazon Games, HoYoPlay, itch.io and Xbox, plus any game you add by hand.
- **Copies the files and updates the launcher**, so the game runs from its new location right away. For launchers that can't be updated from outside, it moves the files and leaves an NTFS junction in the old path.
- **Free up space:** tick games and instantly see how much space you gain and use on each drive.
- **Cleanup:** interrupted downloads, shader caches of games you haven't opened in a month, crash reports and leftover folders of uninstalled games. Never touches saves, mods or Windows files.
- **Tips:** frequently played games to the fastest drive, idle ones to the slowest.
- **Undo** any move from the history.

**Download** `SpostaGiochi.exe` from [Releases](https://github.com/Lucytek/sposta-giochi/releases/latest) and run it: no installation needed. If Windows SmartScreen appears, click *More info → Run anyway* (the app is not code-signed).

⚠️ Beta: try it with a small game first. MIT licensed, provided "as is". Not affiliated with any of the launchers mentioned.

---

Sviluppato da [Lucytek](https://github.com/Lucytek).
