# ChatApp

ChatApp je lokalna chatovacia aplikacia pre Windows. Klient je postaveny vo WPF, server bezi na ASP.NET WebSocketoch a data sa ukladaju do MySQL databazy.

## Co aplikacia dokaze

- registracia a prihlasenie pouzivatelov cez email a heslo
- ukladanie pouzivatelov, priatelstiev a sprav do MySQL
- vyhladavanie pouzivatelov podla emailu
- odosielanie, prijimanie, prijatie a zrusenie ziadosti o priatelstvo
- real-time chat medzi priatelmi cez WebSocket server
- zobrazenie online/offline stavu priatelov
- indikacia, ze druhy pouzivatel prave pise
- historia konverzacie po opatovnom otvoreni chatu
- odosielanie textovych sprav, emoji, GIF suborov a beznych suborov
- ukladanie prijatych suborov z konverzacie
- automaticky pokus o spustenie lokalneho servera z WPF aplikacie
- responzivne rozlozenie chat obrazovky pre uzsie okna

## Poziadavky

- .NET SDK s podporou `net10.0` a `net10.0-windows`
- Docker Desktop alebo iny Docker runtime s podporou `docker compose`

## Ako aplikaciu spustit

1. Spusti MySQL databazu:

   ```powershell
   docker compose up -d
   ```

2. Zbuildi cele riesenie:

   ```powershell
   dotnet build ChatApp.slnx
   ```

3. Spusti WPF klienta:

   ```powershell
   dotnet run --project ChatApp\ChatApp.csproj
   ```

4. V aplikacii si vytvor aspon dva ucty, pridaj si druheho pouzivatela medzi priatelov a po prijati ziadosti mozes zacat chatovat.

## Server

Klient sa pokusi server spustit automaticky, ak najde zbuildeny `ChatApp.Server.exe`. Pri vyvoji ho mozes spustit aj rucne:

```powershell
dotnet run --project ChatApp.Server\ChatApp.Server.csproj
```

Server bezi na:

- HTTP: `http://localhost:5210`
- WebSocket: `ws://localhost:5210/ws`

## Databaza

Databaza sa spusta cez `docker-compose.yml`:

- host: `localhost`
- port: `3306`
- databaza: `wpf_local`
- pouzivatel: `wpfuser`
- heslo: `wpfpass`

Tabulky `users`, `friendships` a `messages` sa vytvoria automaticky pri prvom pripojeni aplikacie alebo servera.

## Uzitocne prikazy

Zastavenie databazy:

```powershell
docker compose down
```

Zastavenie databazy aj s vymazanim dat:

```powershell
docker compose down -v
```
