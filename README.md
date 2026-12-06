# Asset Notify

App Windows per ricevere notifiche periodiche con l'ultima quotazione disponibile di azioni, ETF e criptovalute. Non richiede servizi in background separati e non si avvia automaticamente con Windows.

Per ricevere gli avvisi, lascia **Asset Notify** in esecuzione nell'area di notifica: **X** lo nasconde, **Esci** ferma i controlli. Riavvia l'app manualmente dopo un riavvio di Windows.

Il pannello **Impostazioni** usa un tema scuro. Se Windows è in modalità a contrasto elevato, il pannello usa invece i colori di sistema.

## Avvio e configurazione

1. Avvia `AssetNotify.exe`. Al primo avvio si apre il pannello; dopo il primo salvataggio, i successivi avvii manuali partono nell'area di notifica. Cerca la moneta dorata con il simbolo `$`, anche sotto la freccia delle icone nascoste di Windows.
2. Inserisci le chiavi gratuite dei provider che vuoi usare. Per azioni ed ETF puoi inserire un ISIN (es. `IT0003132476`), premere **Cerca ISIN**, scegliere la quotazione per borsa e valuta e premere **Aggiungi quotazione**. In alternativa, o per le crypto, premi **Aggiungi asset** e inserisci il simbolo manualmente. Ogni nuovo asset parte con una frequenza di **30 minuti**; puoi modificarla in minuti od ore prima di premere **Salva**. Le frequenze già salvate non cambiano.
3. Minimizza o premi **X** per nascondere il pannello: l'app tenta di salvare le modifiche. Se non ci riesce, ritrovi le modifiche e il messaggio di errore quando riapri **Impostazioni**. **Esci** tenta di salvare prima di chiudere l'app; se il salvataggio fallisce, puoi scegliere se uscire comunque senza salvare. Puoi usare **Salva** per vedere subito il percorso del file.

Per verificare subito un asset, seleziona la sua riga e premi **Prova notifica**. L'app chiede una quotazione alla fonte della riga usando la chiave presente nel pannello, anche prima di salvare. La prova usa la quota API e non cambia gli intervalli programmati. Se la fonte non restituisce un prezzo valido, il pannello mostra il motivo e non invia l'avviso.

| Asset | Fonte | Esempi di configurazione |
| --- | --- | --- |
| Azioni ed ETF | [EODHD Free](https://eodhd.com/register) | `AAPL.US` / `USD`, `VTI.US` / `USD`, `ENI.MI` / `EUR`, `SAP.XETRA` / `EUR` |
| Criptovalute | [CoinGecko Demo](https://docs.coingecko.com/demo/reference/authentication) | ID `bitcoin` o `ethereum` / `EUR` |

### Come recuperare le chiavi API

- **Azioni ed ETF (EODHD):** crea un account gratuito dalla pagina [EODHD Free](https://eodhd.com/register), accedi alla [dashboard EODHD](https://eodhd.com/dashboard) e copia il valore **API token**. Incollalo nel campo **Chiave EODHD** delle Impostazioni. La chiave personale è necessaria anche per la ricerca tramite ISIN; il token pubblico `demo` non è sufficiente.
- **Criptovalute (CoinGecko):** crea un account dal [portale CoinGecko](https://www.coingecko.com/account) e recupera la chiave dalla sezione API del [Developer Dashboard](https://www.coingecko.com/en/developers/dashboard). Incollala nel campo **Chiave CoinGecko Demo** delle Impostazioni. Per questa app serve una chiave Demo compatibile con l'header `x-cg-demo-api-key`.

Le chiavi vanno inserite direttamente nel pannello **Impostazioni** e non nel file `apiKey`: quel file è riservato a eventuali prove locali e non viene usato per configurare l'app. Non pubblicare mai le chiavi nel repository o nelle schermate condivise. Asset Notify le salva cifrate nel profilo Windows dell'utente corrente.

Per azioni ed ETF usa il [codice strumento e borsa di EODHD](https://eodhd.com/financial-apis/covered-tickers-eodhd). La valuta o unità inserita per EODHD deve corrispondere a quella della quotazione (per esempio `GBX` per penny britannici): l'app non la verifica né effettua conversioni. La disponibilità dipende dal simbolo e dal piano associato alla chiave. Le quotazioni statunitensi di esempio sono verificabili con il token demo pubblico; quel token non è abilitato per Milano. La copertura effettiva di Milano e delle altre borse europee va verificata con una chiave Free personale.

La [ricerca ISIN](https://eodhd.com/financial-apis/search-api-for-stocks-etfs-mutual-funds) richiede una chiave EODHD personale (il token `demo` non funziona) e consuma una chiamata EODHD. Indica le quotazioni attive trovate; non garantisce che i prezzi siano accessibili con il tuo piano. Dopo la scelta l'app salva il ticker con la borsa e la valuta della quotazione selezionata.

Il primo controllo avviene all'avvio e dopo il salvataggio di un nuovo asset; poi si usa l'intervallo di ciascun asset. Dopo la sospensione non vengono recuperati gli avvisi saltati. La notifica mostra prezzo, valuta e data/ora locale **della quotazione**, non del controllo: a mercato chiuso o con dati ritardati più avvisi possono riportare la stessa quotazione.

Nel pannello, **Ultimo controllo automatico** mostra l'ora effettiva del controllo e l'esito: una richiesta di notifica inviata a Windows o il motivo per cui non è stato inviato un avviso. Passa il mouse sulla cella se il testo è troncato. **Prova notifica** mostra il proprio esito a parte. Se il pannello indica che la notifica è stata richiesta ma non compare, controlla le impostazioni di notifica di Windows.

[EODHD Free](https://eodhd.com/financial-apis/api-limits) prevede 20 chiamate giornaliere e ripristina la quota a mezzanotte UTC. Anche un solo simbolo controllato ogni ora può superare il limite. CoinGecko raggruppa le crypto in scadenza nella stessa richiesta quando possibile e ha una quota separata. Quando Windows disattiva le notifiche o applica **Non disturbare**, l'avviso potrebbe non apparire.

Le impostazioni sono salvate nel profilo utente (`%LOCALAPPDATA%\AssetNotify`). Le credenziali sono cifrate con Windows DPAPI per l'utente corrente.

## Compilazione e verifica

Da Windows con il [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) o successivo:

```powershell
dotnet build .\AssetNotify.csproj -c Release
dotnet run --project .\tests\AssetNotify.Tests.csproj -c Release
dotnet publish .\AssetNotify.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -o .\publish
```

Il file `publish\AssetNotify.exe` richiede il **.NET 10 Desktop Runtime x64**. I test usano risposte API simulate, una configurazione temporanea e non inviano notifiche reali a Windows. Il test della finestra richiede una sessione Windows interattiva.

## Avvio automatico

Per avviare automaticamente l'applicazione all'accesso a Windows, eseguire PowerShell dalla root della repository:

```powershell
.\scripts\Install-AssetNotifyStartup.ps1
```

Lo script verifica la presenza di `publish\AssetNotify.exe` e crea il collegamento `AssetNotify.lnk` nella cartella di avvio dell'utente corrente.
