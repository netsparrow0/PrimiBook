# TradingSystemVirtual – calcolo posizione teorica

Progetto Console C# per .NET Framework 4.8. La nuova voce di menu `4` calcola la posizione teorica dell'ordine sul book applicando le regole `Maintain` / `Climb` del sorgente originale.

## Funzioni

- Login Bridge inizializzato con `OrderExecutionMode.ReadMode`.
- Lettura dell'ordine esistente tramite `OrderMonitor` e del book tramite `BookViewer`.
- Inserimento iniziale di `Tick`, `LimitBidAsk` e `MaxSizeAhead` dopo aver identificato lo strumento dell'ordine.
- `L`: modifica `LimitBidAsk` durante l'esecuzione.
- `M`: modifica `MaxSizeAhead` durante l'esecuzione.
- `Q`: chiude il monitor.
- Ricalcolo periodico sullo snapshot più recente di ordine e book.

## Sicurezza operativa

Questa versione è esclusivamente informativa. `StrategyCalculator` non contiene riferimenti a `OrderManager` e non trasmette, modifica o cancella ordini. Il prezzo calcolato è solo teorico e deve essere verificato dall'utente.

## Dipendenze Sella

Le DLL del Bridge non erano presenti nei file della Libreria usati per generare questo pacchetto. Copiare nella cartella `lib` le DLL della stessa versione già usata dal progetto Bridge funzionante:

- `XRemoting.dll`
- `XRemoting.Data.dll`
- `XRemoting.Flow.dll`

Se nella propria distribuzione i namespace sono contenuti in un numero diverso di assembly, adeguare i tre riferimenti `<Reference>` nel file `TradingSystemVirtual.csproj` ai nomi effettivi delle DLL. Non usare DLL di versioni differenti tra loro.

## Apertura

1. Estrarre lo ZIP in una cartella.
2. Creare la cartella `lib` e copiarvi le DLL Sella indicate sopra.
3. Aprire `TradingSystemVirtual.csproj` con Visual Studio.
4. Verificare che il target sia .NET Framework 4.8 e compilare.
5. Avviare e scegliere `4 - Calcolo posizione teorica`.

Le credenziali sono richieste a runtime e non sono salvate nei sorgenti.

## Nota sul tick

`Tick` è richiesto una sola volta per ogni avvio della funzione di calcolo. In questa prima versione non viene letto dall'anagrafica; `LimitBidAsk` e `MaxSizeAhead` sono modificabili in corsa.
