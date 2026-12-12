# GK2 City Shop Markers 0.1.1 (wersja testowa)

Małe ikony odbudowanych sklepów na oryginalnej dużej mapie Graveyard Keeper 2. Ryby i aptekarz mają własne symbole; pozostałe punkty używają ikon budynków z gry (lub symbolu sklepu, gdy grafika nie jest dostępna). Pod kursorem: nazwa z lokalizacji gry i poziom budynku. Ikony nie przechwytują kliknięć ani przeciągania mapy.

Mod czyta zapisane dane obiektów świata, także istniejącego zapisu, i uwzględnia wyłącznie aktywne budynki typu Vendor z poziomem większym od zera oraz vendorId. Pozycja pochodzi z WgoData, nie ze współrzędnych NPC ani stałej listy parceli. Mapa odświeża się po otwarciu, przerysowaniu lub zakończeniu odbudowy. Bez modyfikowania zapisów i Assembly-CSharp.dll.

## Instalacja (Windows, BepInEx 5)

Zalecane: GK2 Mod Manager, pozycja City Shop Markers. Ręcznie: wypakuj repozytorium do folderu mody w katalogu gry, zamknij grę, uruchom Zbuduj-i-zainstaluj.cmd (można przeciągnąć katalog gry na CMD). Skrypt kompiluje lokalnie, korzystając z bibliotek już dostępnych w grze oraz systemowego csc.exe. Nie pobiera i nie rozpowszechnia bibliotek gry. Instaluje GK2.CityShopMarkers.dll do BepInEx/plugins/GK2.CityShopMarkers/.

Ścisła bramka SHA-256: 7f8170ceee77ca3750aae1532a989f696742ecccb16491090dffb3f52099dfa4 (wariant GK2 Fixes, 1.013.6). Inne wersje pozostają nieaktywne. Nie omijaj bramki. Brak automatycznej aktualizacji istniejącego DLL.

Konfiguracja BepInEx/config/pl.mapshops.gk2.cfg: Wlaczony, Rozmiar (12–64), Podpowiedz. Ustawienia zmieniaj przy wyłączonej grze. Odinstalowanie: przy zamkniętej grze usuń folder GK2.CityShopMarkers z plugins.

## Status i testy

Analiza statyczna dostarczonego Assembly-CSharp.dll: MapPageWidget.Redraw/UpdatePlayerPos, GUIElements.WorldMin/WorldMax, WorldData.gameSceneDataList, GameSceneData.wgoDataList, WgoData.TownBuildingWgoComponent/Position, TownBuildingWgoComponent.IsActive/TierIndex/TownBuildingDef, TownBuildingDef.vendorId/iconId, TownSystem.CreateTownBuildingOnWgo. Projekcja X/Z odpowiada kodowi znacznika gracza. Wykrywanie typów i wybór symboli zależą od danych balansu/lokalizacji, których nie było w przesłanej bibliotece.

Nie kompilowano z pełnym zestawem bibliotek Unity/BepInEx i nie uruchomiono gry. To prototyp do weryfikacji na kopii zapisu. Sprawdź build.log oraz BepInEx/LogOutput.log. Na mapie sprawdź ryby, aptekarza, inne sklepy, nowe i niewybudowane parcele, zmiany poziomu, ponowne otwieranie mapy, brak duplikatów, zgodność pozycji, przewijanie, zmianę rozmiaru okna i zgodność z pozostałymi modami. W razie błędu wyłącz mod w konfiguracji i zachowaj log. Nie instaluj równocześnie innego moda dodającego te same znaczniki bez testu konfliktów.

### 0.1.1

Poprawka na podstawie rzeczywistego build.log z instalacji 0.1.0: zamieniono oba wywołania Harmony.UnpatchAll(Guid) na UnpatchSelf() (CS0619), dodano odwołanie do UnityEngine.UIModule.dll oraz sprawdzenie obecności pliku (CS0012, CS1070). Nie zmieniono bramki SHA-256 ani logiki znaczników. Ponowna kompilacja i test w grze na Windows nadal wymagane.
