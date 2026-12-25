# Wijzigingen

## 1.0.5

### Functies
- Interne versie- en pakketmetadata bijgewerkt naar 1.0.5.
- Het aantal herhaalpogingen per artikel is configureerbaar gemaakt, net als de exponentiële wachttijd bij tijdelijke NNTP-fouten. Herhaalpogingen worden vastgelegd in blijvende logs per download.
- Optionele opschoning toegevoegd voor oude, niet bijgehouden hervattings- en tijdelijke NZB-mappen, met een overzicht van paden, groottes en datums en bevestiging voor handmatige verwijdering.
- Een export van een diagnostiekpakket als ZIP toegevoegd, met recente logs en validatiegegevens van instellingen en servers waarbij gevoelige gegevens zijn afgeschermd.
- Configureerbare bewaartermijnen toegevoegd voor succesvol geverifieerde PAR2-sets en succesvol uitgepakte RAR-archieven.
- Blijvende downloadstatistieken toegevoegd voor de totale hoeveelheid gegevens, gemiddelde snelheid en serverbeschikbaarheid.
- Een actie met bevestiging toegevoegd om bij een mislukte RAR-extractie de bijbehorende uitvoerbestanden, uitgepakte mappen en opgeslagen herstelgegevens te verwijderen, met behoud van de NZB en downloadkaart.
- Door op de appversie te klikken, wordt dit wijzigingsoverzicht geopend; Shift-klik blijft de installatie van de nieuwste release forceren om het updateproces te testen.

### Opgeloste problemen
- Multipart RAR-extractie start nu bij PART1 en beschadigde onderdelen worden gemeld zonder dat downloadkaarten tijdens het uitpakken vastlopen.
- Het versienummer is naar de rechterbenedenhoek verplaatst en de tekst met downloadstatistieken is uit de voettekst verwijderd.
- Het bevestigingsvenster bij de actie Geschiedenis wissen is verwijderd.
- Het bericht bij een lege wachtrij is verticaal gecentreerd in de beschikbare ruimte.
- Een sluitknop toegevoegd aan meldingen in het hoofdvenster.

## 1.0.4
- Blijvende downloadgeschiedenis en logs per download toegevoegd, met pauzeren/hervatten, de wachtrij herschikken, annuleren en opnieuw proberen met opgeslagen artikelonderdelen.
- Overdrachtssnelheid, verstreken tijd en resterende tijd toegevoegd, evenals een gedeelde bandbreedtelimiet, geplande downloads, waarschuwingen bij weinig schijfruimte en meldingen bij voltooiing of fouten.
- De automatische unit-tests uitgebreid voor downloadservices, modellen, instellingen, NNTP-gedrag, archiefverwerking en PAR2-verwerking.
- De interne versie- en pakketmetadata bijgewerkt naar 1.0.4.

## 1.0.3
- Een GitHub Actions-releaseworkflow toegevoegd om Windows-releases te bouwen en te publiceren.

## 1.0.2
- Een versieaanduiding in de app toegevoegd, met controle op GitHub-releases en een link naar nieuwere releases.
- Instellingen opnieuw ingedeeld in categorieën en het positioneren en verslepen van vensters en de applicatiestructuur verbeterd.

## 1.0.1
- Ingebouwde extractie van gedownloade RAR-archieven met wachtwoordondersteuning toegevoegd en de PAR2-herstelverwerking verbeterd.
- De instellingen verbeterd en documentatie voorbereid voor WinApp-debuggen en releases in VS Code.

## 1.0.0
- De eerste versie van de NZB-downloader in C#/WinUI 3 uitgebracht, met NNTP TLS/authenticatie, parallelle artikeldownloads, NZB-bestanden openen en slepen-neerzetten, en import van NZB-bestanden uit RAR-archieven.
- Samenvoegen van yEnc-bestanden, instellingen voor bestemming en server, opslag van inloggegevens in Windows Password Vault en optionele PAR2-verificatie en -reparatie toegevoegd.
