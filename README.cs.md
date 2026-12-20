# s7plus-open (česky)

Knihovna pro **čtení** dat z CPU S7-1500 a S7-1200 přes S7CommPlus s TLS – pro **Python, C#, C a C++** z jednoho
základu. Hlavní dokumentace je anglicky v [README.md](README.md).

Co umí:

- provozní stav CPU (RUN / STOP) a doby cyklu (nastavené i naměřené)
- bloky DB, FB, FC, OB s názvem, číslem, jazykem a časem poslední změny kódu a rozhraní
- symbolické procházení všech proměnných, které CPU nabízí (DB, vstupy, výstupy, merkery, časovače)
- čtení podle jména – **optimalizované i standardní DB**, bez PUT/GET
- aktivní hlášení s texty ve zvoleném jazyce, komentáře proměnných a bloků
- dump CPU do CSV / JSON (bloky, proměnné, hodnoty) pro porovnání před a po změně
- bez TIA Portalu; certifikát CPU se připne otiskem SHA-256, heslo se posílá až po jeho ověření

Je to jen čtení: knihovna nemá zápis proměnných, změnu provozního stavu ani nahrávání programu.

## Ověřeno

- čtení na skutečné CPU 1517F-3 PN, firmware V4.0.4, v RUN (certifikát, stav, cyklus, bloky, asi 200 000
  proměnných, čtení z optimalizovaných i standardních DB a I/Q/M, hlášení, komentáře, dump)
- testy s falešným PLC v C# i Pythonu
- Windows x64; Linux sestavuje CI, na CPU zatím nezkoušeno; macOS zatím nesestaveno
- neověřeno: CPU s ochranou heslem, S7-1200, stav STOP

## Rychlý start (Python)

```
python -m s7plus_open cert 192.168.0.1            # otisk certifikátu – porovnat s TIA Portalem
python -m s7plus_open info 192.168.0.1 --cert AA:BB:...
python -m s7plus_open read 192.168.0.1 --cert AA:BB:... MojeDB.Pocitadlo IArea.Start
```

## Licence

LGPL-3.0-or-later ([LICENSE](LICENSE), [COPYING](COPYING)). Vychází z
[S7CommPlusDriver](https://github.com/thomas-v2/S7CommPlusDriver) (Thomas Wiens), změny v [UPSTREAM.md](UPSTREAM.md).

Projekt není produktem společnosti Siemens AG a není s ní spojen. SIMATIC, S7-1200, S7-1500 a TIA Portal jsou
ochranné známky Siemens AG.
