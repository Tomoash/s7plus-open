# s7plus-open (česky)

Knihovna pro čtení a zápis dat CPU S7-1500 a S7-1200 přes S7CommPlus s TLS – pro **Python, C#, C a C++** z jednoho
základu. Hlavní dokumentace je anglicky v [README.md](README.md).

Co umí:

- provozní stav CPU (RUN / STOP) a doby cyklu (nastavené i naměřené)
- bloky DB, FB, FC, OB s názvem, číslem, jazykem a časem poslední změny kódu a rozhraní
- symbolické procházení všech proměnných, které CPU nabízí (DB, vstupy, výstupy, merkery, časovače)
- čtení podle jména – **optimalizované i standardní DB**, bez PUT/GET
- zápis podle jména; ve výchozím stavu je vypnutý a pro každé spojení se musí povolit
- aktivní hlášení s texty ve zvoleném jazyce, komentáře proměnných a bloků
- dump CPU do CSV / JSON (bloky, proměnné, hodnoty) pro porovnání před a po změně
- bez TIA Portalu; certifikát CPU se připne otiskem SHA-256, heslo se posílá až po jeho ověření

Knihovna nemění provozní stav CPU a nenahrává program. Před zápisem ověří, že se program v CPU nezměnil; po nahrání
změněného programu si adresy načte znovu. Hodnota, která se do typu proměnné nevejde, se odmítne.

## Ověřeno

- čtení s verzí 0.1 na skutečné CPU 1517F-3 PN, firmware V4.0.4, v RUN (certifikát, stav, cyklus, bloky, asi 200 000
  proměnných, čtení z optimalizovaných i standardních DB a I/Q/M, hlášení, komentáře, dump)
- testy s falešným PLC v C# i Pythonu, procházení, čtení a zápis proti simulovanému CPU
- **zápis na skutečné CPU zatím nebyl vyzkoušen**, začněte na zkušebním zařízení
- Windows x64; Linux sestavuje CI, na CPU zatím nezkoušeno; macOS zatím nesestaveno
- neověřeno: CPU s ochranou heslem, S7-1200, stav STOP

## Rychlý start (Python)

```
python -m s7plus_open cert 192.168.0.1            # otisk certifikátu – porovnat s TIA Portalem
python -m s7plus_open info 192.168.0.1 --cert AA:BB:...
python -m s7plus_open read 192.168.0.1 --cert AA:BB:... MojeDB.Pocitadlo IArea.Start
python -m s7plus_open write 192.168.0.1 --cert AA:BB:... --allow-write MojeDB.Zadana=12.5
```

## Licence

LGPL-3.0-or-later ([LICENSE](LICENSE), [COPYING](COPYING)). Vychází z
[S7CommPlusDriver](https://github.com/thomas-v2/S7CommPlusDriver) (Thomas Wiens), změny v [UPSTREAM.md](UPSTREAM.md).

Projekt není produktem společnosti Siemens AG a není s ní spojen. SIMATIC, S7-1200, S7-1500 a TIA Portal jsou
ochranné známky Siemens AG.
