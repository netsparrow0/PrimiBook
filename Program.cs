
using SellaBridgeLoginTest;
using System;
using System.Collections.Generic;
using System.Net;
using System.Globalization;
using System.Threading;
using XRemoting;
using XRemoting.Data;
using XRemoting.Flow;
using TradingSystemMonitor;
using TradingSystemVirtual.Strategy;

namespace TradingSystemVirtual
{
    class Program
    {
        private static readonly object ConsoleLock = new object();

        static void Main(string[] args)
        {
            bool sessionInitialized = false;

            try
            {
                // Modalità ReadMode: sessione informativa, senza funzioni dispositive.
                Session.Init(OrderExecutionMode.RealMode);
                Session.Proxy = WebRequest.DefaultWebProxy;
                sessionInitialized = true;

                LoginBag login = new LoginBag();

                Console.Write("Codice cliente: ");
                login.UserName = Console.ReadLine();

                Console.Write("PIN: ");
                login.Pin = ReadSecret();

                Console.WriteLine("\nEseguo primo login...");
                Session.Login(login);

                Console.WriteLine("Primo login completato");
                Console.WriteLine("LoginMode server: " + login.LoginMode);

                Console.Write("Token OTP: ");
                login.TokenPassword = ReadSecret();

                Console.WriteLine("\nEseguo secondo login...");
                Session.Login(login);

                if (!Session.LoggedIn)
                    throw new ApplicationException("Login fallito.");

                Console.WriteLine("\nLogin OK.");

                bool exit = false;

                while (!exit && Session.LoggedIn)
                {
                    Console.WriteLine();
                    Console.WriteLine("================================");
                    Console.WriteLine("      TRADING SYSTEM VIRTUAL");
                    Console.WriteLine("================================");
                    Console.WriteLine("1 - Apri / cambia Book");
                    Console.WriteLine("2 - Monitora ordine esistente");
                    Console.WriteLine("3 - Monitora ordine + Book");
                    Console.WriteLine("0 - Esci");
                    Console.WriteLine("================================");
                    Console.Write("Selezione: ");

                    switch (Console.ReadLine())
                    {
                        case "1":
                            OpenBookMenu();
                            break;

                        case "2":
                            MonitorOrderMenu();
                            break;

                        case "3":
                            MonitorOrderWithBook();
                            break;

                        case "0":
                            exit = true;
                            break;

                        default:
                            Console.WriteLine("Scelta non valida.");
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("\nERRORE:");
                Console.WriteLine(ex);
            }
            finally
            {
                if (sessionInitialized && Session.LoggedIn)
                {
                    try
                    {
                        Session.Logout();
                        Console.WriteLine("\nSessione chiusa.");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine(
                            "Errore durante logout: " + ex.Message);
                    }
                }
            }

            Console.WriteLine("\nPremi INVIO per uscire.");
            Console.ReadLine();
        }

        // =====================================================
        // MONITOR ORDINE
        // =====================================================

        private static void MonitorOrderMenu()
        {
            Console.WriteLine();
            Console.WriteLine("================================");
            Console.WriteLine("        MONITOR ORDINE");
            Console.WriteLine("================================");
            Console.WriteLine("Inserisci il codice dell'ordine già esistente.");
            Console.WriteLine("INVIO per tornare al menu.");

            Console.Write("\nnOrdine: ");
            string orderCode = Console.ReadLine();

            if (string.IsNullOrWhiteSpace(orderCode))
                return;

            try
            {
                using (OrderMonitor monitor =
                    new OrderMonitor(orderCode.Trim()))
                {
                    monitor.Information += message =>
                    {
                        lock (ConsoleLock)
                        {
                            Console.WriteLine(
                                "\n[INFO] " + message);
                        }
                    };

                    monitor.Error += message =>
                    {
                        lock (ConsoleLock)
                        {
                            Console.WriteLine(
                                "\n[ERRORE] " + message);
                        }
                    };

                    monitor.OrderUpdated += order =>
                    {
                        PrintOrder(order);
                    };

                    Console.WriteLine(
                        "\nAvvio sottoscrizione OrderStatus...");

                    monitor.Start();

                    Console.WriteLine();
                    Console.WriteLine(
                        "Monitor attivo. Premi Q per interrompere.");
                    Console.WriteLine(
                        "In attesa degli aggiornamenti dell'ordine...");

                    while (true)
                    {
                        ConsoleKeyInfo key = Console.ReadKey(true);

                        if (key.Key == ConsoleKey.Q)
                            break;
                    }
                }

                Console.WriteLine("\nMonitor ordine chiuso.");
            }
            catch (Exception ex)
            {
                Console.WriteLine("\nErrore monitor ordine:");
                Console.WriteLine(ex);
            }
        }

        // =====================================================
        // VISUALIZZAZIONE DATI ORDINE
        // =====================================================

        private static void PrintOrder(OrderData order)
        {
            lock (ConsoleLock)
            {
                Console.WriteLine();
                Console.WriteLine("--------------------------------");
                Console.WriteLine("        AGGIORNAMENTO ORDINE");
                Console.WriteLine("--------------------------------");

                Console.WriteLine(
                    "Codice ordine:       " + order.OrderCode);

                Console.WriteLine(
                    "Mercato:             " + order.MarketCode);

                Console.WriteLine(
                    "Strumento:           " + order.InstrumentCode);

                Console.WriteLine(
                    "Lato:                " +
                    (string.IsNullOrEmpty(order.Side)
                        ? "Non identificato"
                        : order.Side));

                Console.WriteLine(
                    "Stato:               " + order.Status);

                Console.WriteLine(
                    "Priorità stato:      " + order.StatusPriority);

                Console.WriteLine(
                    "Prezzo limite:       " +
                    order.PriceLimit.ToString(
                        "0.000", CultureInfo.InvariantCulture));

                Console.WriteLine(
                    "Quantità:            " + order.Quantity);

                Console.WriteLine(
                    "Quantità eseguita:   " + order.ExecutedQuantity);

                Console.WriteLine(
                    "Quantità residua:    " + order.RemainingQuantity);

                Console.WriteLine(
                    "Prezzo medio eseg.:  " + order.AverageExecutedPrice.ToString("0.000", CultureInfo.InvariantCulture));

                Console.WriteLine(
                    "Ordine attivo:       " +
                    (order.IsActive ? "SI" : "NO"));

                Console.WriteLine(
                    "--------------------------------");
            }
        }


        // =====================================================
        // MONITOR COMBINATO ORDINE + BOOK (SOLO LETTURA)
        // =====================================================

        private static void MonitorOrderWithBook()
        {
            Console.WriteLine();
            Console.WriteLine("================================");
            Console.WriteLine("     MONITOR ORDINE + BOOK");
            Console.WriteLine("================================");
            Console.Write("Codice ordine esistente (nOrdine): ");
            string orderCode = Console.ReadLine();
            if (string.IsNullOrWhiteSpace(orderCode)) return;

            try
            {
                using (OrderMonitor orderMonitor = new OrderMonitor(orderCode.Trim()))
                {
                    // Coda thread-safe: gli eventi arrivano dal dispatcher Sella,
                    // mentre la schermata combinata viene aggiornata dal thread principale.
                    object eventSync = new object();
                    Queue<string> eventLog = new Queue<string>();
                    OrderData lastEventOrder = null;

                    orderMonitor.OrderUpdated += updated =>
                    {
                        // Gli OrderUpdated dello snapshot iniziale non sono refresh.
                        if (!orderMonitor.SnapshotCompleted)
                            return;

                        lock (eventSync)
                        {
                            string timestamp = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
                            string changes = DescribeOrderChanges(lastEventOrder, updated);
                            eventLog.Enqueue("[ORDER " + timestamp + "] " + changes);
                            lastEventOrder = updated.Clone();

                            // Manteniamo solo gli ultimi 8 messaggi per non allargare la schermata.
                            while (eventLog.Count > 8)
                                eventLog.Dequeue();
                        }
                    };

                    orderMonitor.Information += message =>
                    {
                        lock (ConsoleLock) Console.WriteLine("\n[INFO] " + message);
                    };
                    orderMonitor.Error += message =>
                    {
                        lock (ConsoleLock) Console.WriteLine("\n[ERRORE] " + message);
                    };
                    orderMonitor.Diagnostic += message =>
                    {
                        lock (eventSync)
                        {
                            eventLog.Enqueue("[DIAGNOSTICA " + DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "] " + message);
                            while (eventLog.Count > 8)
                                eventLog.Dequeue();
                        }
                    };

                    Console.WriteLine("\nAvvio lettura OrderStatus...");
                    orderMonitor.Start();

                    DateTime deadline = DateTime.Now.AddSeconds(15);
                    while (!orderMonitor.SnapshotCompleted && DateTime.Now < deadline)
                        Thread.Sleep(100);

                    if (!orderMonitor.SnapshotCompleted)
                    {
                        Console.WriteLine("Timeout: snapshot OrderStatus non completato.");
                        return;
                    }

                    OrderData order = orderMonitor.CurrentOrder;
                    if (order == null)
                    {
                        Console.WriteLine("Ordine non trovato nello snapshot odierno.");
                        return;
                    }

                    // Baseline: da questo momento registriamo solo i refresh successivi allo snapshot.
                    lock (eventSync)
                        lastEventOrder = order.Clone();

                    string instrumentCode = order.MarketCode + "." + order.InstrumentCode;
                    Console.WriteLine("Strumento ordine: " + instrumentCode);
                    InstrumentRecord selected = new InstrumentLookup().Find(instrumentCode);
                    if (selected == null)
                    {
                        Console.WriteLine("Strumento non trovato nell'anagrafica: impossibile aprire il Book.");
                        return;
                    }

                    Console.WriteLine("Descrizione: " + selected.Description);
                    Console.WriteLine("BookLevels anagrafica: " + selected.BookLevels);

                    decimal tick = ReadStrategyDecimal("Tick (> 0): ", true);
                    decimal limitBidAsk = ReadStrategyDecimal("LimitBidAsk: ", true);
                    decimal maxSizeAhead = ReadStrategyDecimal("MaxSizeAhead (>= 0): ", false);
                    StrategySettings settings = new StrategySettings(limitBidAsk, maxSizeAhead, tick);
                    StrategyEngine strategy = new StrategyEngine(
                        order.OrderCode, instrumentCode, settings,
                        message => { lock (ConsoleLock) Console.WriteLine("[STRATEGY] " + message); });
                    strategy.ModificationProposed += (price, reason) =>
                    {
                        lock (ConsoleLock)
                            Console.WriteLine("[SIMULAZIONE] Prezzo proposto: " +
                                price.ToString("0.000", CultureInfo.InvariantCulture) + " | " + reason);
                    };
                    strategy.OnOrderUpdated(order);
                    orderMonitor.OrderUpdated += strategy.OnOrderUpdated;
                    // Recupera eventuali aggiornamenti arrivati durante l'inserimento dei parametri.
                    strategy.OnOrderUpdated(orderMonitor.CurrentOrder);

                    using (BookViewer book = new BookViewer(selected.ToInstrumentKey()))
                    {
                        book.ShowOnConsole = false;
                        book.Start();
                        deadline = DateTime.Now.AddSeconds(15);
                        while (!book.IsReady && DateTime.Now < deadline)
                            Thread.Sleep(100);

                        if (!book.IsReady)
                        {
                            Console.WriteLine("Timeout: snapshot Book non ricevuto.");
                            return;
                        }

                        Console.WriteLine("\nMonitor combinato attivo. Premi Q per terminare.");
                        bool quit = false;
                        var timerClock = System.Diagnostics.Stopwatch.StartNew();
                        long lastTimerSecond = 0;
                        while (!quit)
                        {
                            OrderData currentOrder = orderMonitor.CurrentOrder;
                            BookSnapshot snapshot = book.GetSnapshot();
                            if (snapshot != null)
                                strategy.OnBookUpdated(snapshot);

                            long currentSecond = timerClock.ElapsedMilliseconds / 1000;
                            if (currentSecond > lastTimerSecond)
                            {
                                lastTimerSecond = currentSecond;
                                strategy.OnTimer();
                            }
                            if (currentOrder != null && snapshot != null)
                            {
                                List<string> recentEvents;
                                lock (eventSync)
                                    recentEvents = new List<string>(eventLog);

                                PrintCombinedMonitor(currentOrder, snapshot, recentEvents);
                            }

                            DateTime next = DateTime.Now.AddMilliseconds(500);
                            while (DateTime.Now < next)
                            {
                                if (Console.KeyAvailable)
                                {
                                    ConsoleKeyInfo key = Console.ReadKey(true);
                                    if (key.Key == ConsoleKey.Q) { quit = true; break; }
                                }
                                Thread.Sleep(50);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("\nErrore monitor combinato:");
                Console.WriteLine(ex);
            }
        }

        private static decimal ReadStrategyDecimal(string prompt, bool positive)
        {
            while (true)
            {
                Console.Write(prompt);
                string input = Console.ReadLine();
                if (input == null) throw new InvalidOperationException("Input terminato.");
                decimal value;
                string normalized = input.Trim().Replace(',', '.');
                if (decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out value) && (positive ? value > 0 : value >= 0))
                    return value;
                Console.WriteLine("Valore non valido. Usa un numero " + (positive ? "maggiore di zero." : "non negativo."));
            }
        }

        private static void PrintCombinedMonitor(OrderData order, BookSnapshot book, List<string> recentEvents)
        {
            lock (ConsoleLock)
            {
                Console.Clear();
                Console.WriteLine("================= ORDINE + BOOK (SOLO LETTURA) =================");
                Console.WriteLine("Ordine:       " + order.OrderCode);
                Console.WriteLine("Strumento:    " + order.MarketCode + "." + order.InstrumentCode);
                Console.WriteLine("Lato:         " + order.Side + "    Stato: " + order.Status +
                    "    Attivo: " + (order.IsActive ? "SI" : "NO"));
                Console.WriteLine("Prezzo ordine:" + order.PriceLimit.ToString("0.000", CultureInfo.InvariantCulture) +
                    "    Residuo: " + order.RemainingQuantity.ToString("0.##", CultureInfo.InvariantCulture));
                Console.WriteLine("Eseguita:     " + order.ExecutedQuantity.ToString("0.##", CultureInfo.InvariantCulture) +
                    " / " + order.Quantity.ToString("0.##", CultureInfo.InvariantCulture));
                Console.WriteLine("-----------------------------------------------------------------");
                Console.WriteLine(" LIV | BID QTA       BID PREZZO || ASK PREZZO      ASK QTA");
                Console.WriteLine("-----------------------------------------------------------------");
                for (int i = 0; i < book.Bids.Length && i < book.Asks.Length; i++)
                {
                    BookLevelSnapshot bid = book.Bids[i];
                    BookLevelSnapshot ask = book.Asks[i];
                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                        " {0,2}  | {1,12} {2,13} || {3,13} {4,12}",
                        i + 1, FormatBookValue(bid.Quantity), FormatBookValue(bid.Price),
                        FormatBookValue(ask.Price), FormatBookValue(ask.Quantity)));
                }
                Console.WriteLine("-----------------------------------------------------------------");
                Console.WriteLine("Book aggiornato: " + book.Timestamp.ToString("HH:mm:ss.fff"));
                Console.WriteLine("--- EVENTI ORDERSTATUS (ultimi 8) ---");
                if (recentEvents == null || recentEvents.Count == 0)
                    Console.WriteLine("Nessun refresh ordine successivo allo snapshot rilevato.");
                else
                    foreach (string item in recentEvents)
                        Console.WriteLine(item);
                Console.WriteLine("Prezzi OrderStatus e Book visualizzati nelle unità ricevute dal Bridge.");
                Console.WriteLine("Nessuna modifica o invio ordini viene eseguito da questa schermata.");
                Console.WriteLine("Premi Q per uscire.");
            }
        }

        private static string DescribeOrderChanges(OrderData previous, OrderData current)
        {
            if (previous == null)
                return "Primo aggiornamento ordine ricevuto dopo lo snapshot.";

            List<string> changes = new List<string>();

            if (previous.Status != current.Status)
                changes.Add("Stato " + previous.Status + " -> " + current.Status);
            if (previous.PriceLimit != current.PriceLimit)
                changes.Add("Prezzo " + previous.PriceLimit.ToString("0.000", CultureInfo.InvariantCulture) +
                    " -> " + current.PriceLimit.ToString("0.000", CultureInfo.InvariantCulture));
            if (previous.Quantity != current.Quantity)
                changes.Add("Quantità " + previous.Quantity + " -> " + current.Quantity);
            if (previous.ExecutedQuantity != current.ExecutedQuantity)
                changes.Add("Eseguita " + previous.ExecutedQuantity + " -> " + current.ExecutedQuantity);
            if (previous.RemainingQuantity != current.RemainingQuantity)
                changes.Add("Residua " + previous.RemainingQuantity + " -> " + current.RemainingQuantity);
            if (previous.AverageExecutedPrice != current.AverageExecutedPrice)
                changes.Add("Prezzo medio eseguito " + previous.AverageExecutedPrice.ToString("0.000", CultureInfo.InvariantCulture) + " -> " + current.AverageExecutedPrice.ToString("0.000", CultureInfo.InvariantCulture));

            return changes.Count == 0
                ? "Refresh ricevuto: nessuna variazione nei campi monitorati."
                : "MODIFICA: " + string.Join("; ", changes);
        }

        private static string FormatBookValue(decimal? value)
        {
            return value.HasValue
                ? value.Value.ToString("0.####", CultureInfo.InvariantCulture)
                : "-";
        }

        // =====================================================
        // RICERCA E VISUALIZZAZIONE BOOK
        // =====================================================

        private static void OpenBookMenu()
        {
            Console.WriteLine();
            Console.WriteLine("================================");
            Console.WriteLine("          RICERCA BOOK");
            Console.WriteLine("================================");
            Console.WriteLine("1 - Ricerca diretta MERCATO.CODE");
            Console.WriteLine("2 - Ricerca per mercato / descrizione");
            Console.WriteLine("0 - Indietro");
            Console.Write("Selezione: ");

            string choice = Console.ReadLine();

            if (choice == "0")
                return;

            InstrumentLookup lookup = new InstrumentLookup();

            try
            {
                InstrumentRecord selected = null;

                if (choice == "1")
                {
                    Console.Write(
                        "\nStrumento (es. IDEM.FIB0327): ");

                    string input = Console.ReadLine();

                    if (string.IsNullOrWhiteSpace(input))
                        return;

                    input = input.Trim().ToUpperInvariant();

                    if (!input.Contains("."))
                    {
                        Console.WriteLine(
                            "Formato non valido. Usa MERCATO.CODE.");
                        return;
                    }

                    Console.WriteLine(
                        "\nRicerca diretta strumento " + input + "...");

                    selected = lookup.Find(input);

                    if (selected == null)
                    {
                        Console.WriteLine(
                            "Strumento non trovato nell'anagrafica.");
                        return;
                    }
                }
                else if (choice == "2")
                {
                    Console.Write("\nMercato (es. MTA): ");

                    string marketCode = Console.ReadLine();

                    if (string.IsNullOrWhiteSpace(marketCode))
                        return;

                    marketCode = marketCode.Trim().ToUpperInvariant();

                    Console.WriteLine(
                        "\nCaricamento anagrafica " + marketCode + "...");

                    if (!lookup.LoadMarket(marketCode))
                    {
                        Console.WriteLine(
                            "Nessuna anagrafica disponibile.");
                        return;
                    }

                    Console.WriteLine("Anagrafiche caricate.");

                    selected = SelectInstrument(lookup);

                    if (selected == null)
                        return;
                }
                else
                {
                    Console.WriteLine("Scelta non valida.");
                    return;
                }

                InstrumentKey instrument = selected.ToInstrumentKey();

                Console.WriteLine("\n================================");
                Console.WriteLine("       STRUMENTO SELEZIONATO");
                Console.WriteLine("================================");
                Console.WriteLine("Descrizione: " + selected.Description);
                Console.WriteLine("StockCode:   " + selected.StockCode);
                Console.WriteLine("MarketCode:  " + selected.MarketCode);
                Console.WriteLine("PushCode:    " + selected.PushCode);
                Console.WriteLine("BookLevels:  " + selected.BookLevels);

                Console.WriteLine("\nAvvio Book...");

                using (BookViewer book = new BookViewer(instrument))
                {
                    book.Start();

                    Console.WriteLine(
                        "\nBook attivo. Premi Q per chiuderlo.");

                    while (Console.ReadKey(true).Key != ConsoleKey.Q)
                    {
                    }
                }

                Console.WriteLine("\nBook chiuso.");
            }
            catch (Exception ex)
            {
                Console.WriteLine("\nErrore Book:");
                Console.WriteLine(ex);
            }
        }

        // =====================================================
        // SELEZIONE STRUMENTO
        // =====================================================

        private static InstrumentRecord SelectInstrument(
            InstrumentLookup lookup)
        {
            while (true)
            {
                Console.WriteLine();
                Console.WriteLine("--- RICERCA STRUMENTO ---");
                Console.WriteLine("Usa * e ? come caratteri jolly.");
                Console.WriteLine("Esempi: EN* - *ENERGIA* - FIB0327");
                Console.WriteLine(
                    "INVIO per tornare al menu principale.");

                Console.Write("\nRicerca: ");

                string pattern = Console.ReadLine();

                if (string.IsNullOrWhiteSpace(pattern))
                    return null;

                List<InstrumentRecord> results =
                    lookup.Search(pattern);

                if (results.Count == 0)
                {
                    Console.WriteLine("Nessun risultato.");
                    continue;
                }

                Console.WriteLine(
                    "\nRisultati trovati: " + results.Count);

                for (int i = 0; i < results.Count; i++)
                {
                    InstrumentRecord item = results[i];

                    Console.WriteLine(
                        (i + 1) + ") " +
                        item.StockCode + " | " +
                        item.Description + " | " +
                        item.PushCode + " | " +
                        item.BookLevels + " livelli");
                }

                Console.WriteLine("0 - Nuova ricerca");
                Console.Write("Numero strumento: ");

                int selection;

                if (int.TryParse(
                    Console.ReadLine(),
                    out selection))
                {
                    if (selection == 0)
                        continue;

                    if (selection >= 1 &&
                        selection <= results.Count)
                    {
                        return results[selection - 1];
                    }
                }

                Console.WriteLine("Selezione non valida.");
            }
        }

        // =====================================================
        // LETTURA PIN E OTP
        // =====================================================

        private static string ReadSecret()
        {
            string value = "";
            ConsoleKeyInfo key;

            while ((key = Console.ReadKey(true)).Key != ConsoleKey.Enter)
            {
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (value.Length > 0)
                        value = value.Substring(0, value.Length - 1);
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    value += key.KeyChar;
                }
            }

            Console.WriteLine();
            return value;
        }
    }
}
