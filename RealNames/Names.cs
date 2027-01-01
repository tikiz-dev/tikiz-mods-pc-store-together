namespace Tikiz.RealNames
{
    // partId | brand | name | product type (empty = word of the category, "-" = none, "German/English" = own word)
    // Chosen to match what the game shows: socket, memory type, AGP or PCIe, SATA, capacity, wattage, price class, and kind of product.
    internal static class Names
    {
        internal const string Brands = "Sans=Logitech;IronLine=HyperX;Vyper=Razer;FrostCore=SteelSeries;PulseX=Corsair;Kryon=ASUS ROG;Halven=NVIDIA;Intrex=Intel";

        internal const string Table = @"
1000|Fractal Design|Fractal Design Pop Mini Silent
1001|ASUS|ASUS Prime AP201
1002|Cooler Master|Cooler Master MasterBox Q300L
1003|ASUS|ASUS TUF Gaming GT502
1004|NZXT|NZXT H5 Flow
1005|be quiet!|be quiet! Pure Base 500DX
1006|Corsair|Corsair 4000D Airflow
1007|Lian Li|Lian Li LANCOOL 216
1008|NZXT|NZXT H7 Flow
1009|Corsair|Corsair 5000D Airflow
1010|Lian Li|Lian Li O11 Dynamic EVO
1011|be quiet!|be quiet! Silent Base 802
1012|NZXT|NZXT H9 Flow
1013|Lian Li|Lian Li O11 Dynamic EVO XL
1014|Corsair|Corsair 7000D Airflow
1015|ASUS|ASUS ROG Hyperion GR701
1016|NZXT|NZXT H9 Elite
1017|Lian Li|Lian Li O11 Vision
1018|ASUS|ASUS ROG Strix Helios GX601
1019|Corsair|Corsair 9000D RGB Airflow
1020|be quiet!|be quiet! Light Base 900 FX White
2300|ASUS|ASUS H110M-K D3
2301|GIGABYTE|GIGABYTE GA-B150M-D3H DDR3
2302|ASUS|ASUS Z170-P D3
2000|ASUS|ASUS PRIME H270M-PLUS
2200|MSI|MSI B250M PRO-VDH
2201|GIGABYTE|GIGABYTE GA-Z270P-D3
2202|MSI|MSI Z590-A PRO
2203|GIGABYTE|GIGABYTE Z590 AORUS ELITE
2204|MSI|MSI MAG Z790 TOMAHAWK DDR4
2205|GIGABYTE|GIGABYTE Z790 AORUS ELITE AX DDR4
2206|ASUS|ASUS ROG STRIX Z690-A GAMING D4
3100|Intel|Intel Core i3-6100
3000|Intel|Intel Core i3-7100
3101|Intel|Intel Core i5-7500
3001|Intel|Intel Core i7-7700
3102|Intel|Intel Core i5-11600K
3103|Intel|Intel Core i7-11700K
3104|Intel|Intel Core i7-14700K
3105|Intel|Intel Core i9-14900K
3106|Intel|Intel Core i9-14900KS
4000|ARCTIC|ARCTIC Freezer 7 X
4200|be quiet!|be quiet! Pure Rock Slim 2
4100|ARCTIC|ARCTIC Freezer 36
4201|ARCTIC|ARCTIC Freezer 36 Black
4101|be quiet!|be quiet! Pure Rock 2
4202|Cooler Master|Cooler Master Hyper 212 RGB
4102|be quiet!|be quiet! Shadow Rock 3
4203|Thermalright|Thermalright Peerless Assassin 140
4204|Noctua|Noctua NH-U12A
4103|Noctua|Noctua NH-U14S
4104|be quiet!|be quiet! Dark Rock Pro 5
4205|be quiet!|be quiet! Dark Rock Elite
4105|Noctua|Noctua NH-D15
4106|Noctua|Noctua NH-D15 G2
5200|Crucial|Crucial DDR3L 8 GB
5201|Crucial|Crucial Ballistix DDR3 16 GB
5000|Corsair|Corsair Vengeance LPX DDR4 8 GB
5100|Corsair|Corsair Vengeance LPX DDR4 16 GB
5101|Kingston|Kingston FURY Beast DDR4 16 GB
5102|Kingston|Kingston FURY Beast DDR4 32 GB
5103|G.SKILL|G.SKILL Ripjaws V DDR4 32 GB
5104|G.SKILL|G.SKILL Ripjaws V DDR4 64 GB
5105|G.SKILL|G.SKILL Trident Z RGB DDR4 64 GB
5106|G.SKILL|G.SKILL Trident Z RGB DDR4 128 GB
6200|NVIDIA|NVIDIA GeForce FX 5200
6201|NVIDIA|NVIDIA GeForce 6200
6202|NVIDIA|NVIDIA GeForce 6600
6205|NVIDIA|NVIDIA GeForce 6600 GT
6203|NVIDIA|NVIDIA GeForce 6800
6204|NVIDIA|NVIDIA GeForce 7600 GS
6206|NVIDIA|NVIDIA GeForce 7600 GT
6207|NVIDIA|NVIDIA GeForce 7800 GS
6000|NVIDIA|NVIDIA GeForce GTX 1060
6100|NVIDIA|NVIDIA GeForce RTX 2060
6101|NVIDIA|NVIDIA GeForce RTX 2070
6003|NVIDIA|NVIDIA GeForce RTX 3060
6102|NVIDIA|NVIDIA GeForce RTX 3070
6001|NVIDIA|NVIDIA GeForce RTX 5060
6103|NVIDIA|NVIDIA GeForce RTX 4070
6002|NVIDIA|NVIDIA GeForce RTX 5060 Ti
6004|NVIDIA|NVIDIA GeForce RTX 4080
6104|NVIDIA|NVIDIA GeForce RTX 5070
6105|NVIDIA|NVIDIA GeForce RTX 5080
6106|NVIDIA|NVIDIA GeForce RTX 5090
7000|be quiet!|be quiet! System Power 10 450 W
7100|Thermaltake|Thermaltake Smart 500 W
7101|Corsair|Corsair CX550 550 W
7102|Corsair|Corsair CX650 650 W
7103|Corsair|Corsair RM750e 750 W
7104|Corsair|Corsair RM850e 850 W
7105|Corsair|Corsair RM1000x 1000 W
7106|Corsair|Corsair HX1200 1200 W
8000|Samsung|Samsung PM871b SSD 256 GB
8100|Samsung|Samsung PM871b SSD 512 GB
8101|Samsung|Samsung 870 EVO SSD 1 TB
8102|Samsung|Samsung 870 EVO SSD 2 TB
8103|Samsung|Samsung 870 EVO SSD 4 TB
8104|Samsung|Samsung 870 QVO SSD 8 TB
8105|Seagate|Seagate Exos SATA 12 TB
8106|Seagate|Seagate Exos SATA 16 TB
10006|Logitech|Logitech N305|Ziffernblock/Number Pad
10005|Logitech|Logitech K120|
10001|Logitech|Logitech K280e|
10010|HyperX|HyperX Alloy Core RGB|
10015|Razer|Razer Ornata V3|
10020|SteelSeries|SteelSeries Apex 5|
10025|Corsair|Corsair K70 CORE|
10030|ASUS ROG|ASUS ROG Azoth|
10035|Logitech|Logitech B100|
10011|HyperX|HyperX Pulsefire Core|
10000|Logitech|Logitech Signature M650|
10016|Razer|Razer DeathAdder Essential|
10021|SteelSeries|SteelSeries Aerox 3|
10026|Corsair|Corsair Sabre RGB Pro|
10031|ASUS ROG|ASUS ROG Harpe Ace|
10036|Logitech|Logitech H111|
10003|Logitech|Logitech H390|
10012|HyperX|HyperX Cloud Stinger 2|
10017|Razer|Razer BlackShark V2 X|
10022|SteelSeries|SteelSeries Arctis Nova 3|
10027|Corsair|Corsair HS80 RGB|
10032|ASUS ROG|ASUS ROG Delta II|
10230|Dell|Dell E1920H 19""|
10060|Dell|Dell E2222H 22""|
10231|Dell|Dell P2422H 24""|
10061|AOC|AOC 24G2 24""|
10062|MSI|MSI G27C4X 27""|Curved-Monitor/Curved Monitor
10232|ASUS|ASUS ProArt PA278CV 27""|
10240|ASUS|ASUS TUF Gaming VG27AQ 27""|
10242|GIGABYTE|GIGABYTE G34WQC 34""|Breitbildmonitor/Wide Monitor
10241|Samsung|Samsung Odyssey G5 32""|Curved-Monitor/Curved Monitor
10233|LG|LG 34WN80C 34""|Breitbildmonitor/Wide Monitor
10243|Samsung|Samsung Odyssey G9 49""|Breitbildmonitor/Wide Monitor
10037|Logitech|Logitech S150|
10014|Creative|Creative Pebble V2|
10007|Logitech|Logitech Z200|
10019|Razer|Razer Nommo V2 X|
10024|SteelSeries|SteelSeries Arena 3|
10029|Edifier|Edifier R1280T|
10034|Audioengine|Audioengine A5+|
10050|Logitech|Logitech F310|
10051|Logitech|Logitech Extreme 3D Pro|Flightstick/Flight Stick
10052|SteelSeries|SteelSeries Stratus Duo|
10053|Razer|Razer Tartarus V2|Makro-Pad/Macro Pad
10004|Logitech|Logitech Studio Series|
10009|Logitech|Logitech Desk Mat Studio|Schreibtischmatte/Desk Mat
10013|HyperX|HyperX Pulsefire Mat|
10018|Razer|Razer Gigantus V2|
10023|SteelSeries|SteelSeries QcK Heavy|
10028|Corsair|Corsair MM350 PRO|
10033|ASUS ROG|ASUS ROG Moonstone Ace L|
10043|Logitech|Logitech Brio 100|
10008|Logitech|Logitech C920|
10038|HyperX|HyperX Vision S|
10039|Razer|Razer Kiyo|
10040|AVerMedia|AVerMedia PW315|
10041|Elgato|Elgato Facecam MK.2|
10042|ASUS ROG|ASUS ROG Eye S|
10002|Kensington|Kensington ErgoSoft|
10220|Big Joe|Big Joe Milano|Sitzsack/Bean Bag
10221|Big Joe|Big Joe Fuf|Sitzsack/Bean Bag
10070|IKEA|IKEA FLINTAN|Bürostuhl/Task Chair
10222|Fatboy|Fatboy Original|Lounger/Lounger
10200|IKEA|IKEA MILLBERGET|Chefsessel/Manager Chair
10223|Yogibo|Yogibo Midi|Sitzsack/Bean Bag
10201|SIHOO|SIHOO M18|Netzstuhl/Mesh Chair
10071|DXRacer|DXRacer Formula|Racing-Stuhl/Racer Chair
10224|Lovesac|Lovesac CitySac|Lounger/Lounger
10210|AKRacing|AKRacing Core EX|Racing-Sitz/Racing Seat
10202|HON|HON Ignition 2.0|Bürostuhl/Office Chair
10072|Razer|Razer Iskur X|Gaming-Stuhl/Gaming Chair
10211|noblechairs|noblechairs EPIC|Gaming-Stuhl/Gaming Chair
10203|La-Z-Boy|La-Z-Boy Delano|Chefsessel/Executive Chair
10212|Corsair|Corsair T3 RUSH|Gaming-Stuhl/Gaming Chair
10213|ASUS ROG|ASUS ROG Chariot|Gaming-Stuhl/Gaming Chair
10110|Elgato|Elgato Stream Deck Mini|-
10112|Elgato|Elgato Stream Deck Neo|-
10114|Elgato|Elgato Stream Deck MK.2|-
10117|Elgato|Elgato Stream Deck +|-
10118|Elgato|Elgato Stream Deck XL|-
10111|HyperX|HyperX SoloCast|
10113|Razer|Razer Seiren V3 Chroma|
10116|SteelSeries|SteelSeries Alias|
10119|Shure|Shure SM7B|
10120|Anbernic|Anbernic RG35XX|Taschenkonsole/Pocket Player
10121|Nintendo|Nintendo Switch Lite|-
10122|Nintendo|Nintendo Switch OLED|-
10123|Valve|Valve Steam Deck|-
10124|ASUS ROG|ASUS ROG Ally|-
10130|TP-Link|TP-Link Archer C54|
10131|TP-Link|TP-Link Deco M4|Mesh-WLAN/Mesh Wi-Fi
10132|ASUS|ASUS TUF-AX3000|
10133|NETGEAR|NETGEAR Nighthawk RS200|
10134|ASUS ROG|ASUS ROG Rapture GT-AX6000|
10140|Anker|Anker 322|USB-C-Kabel/USB-C Cable
10141|UGREEN|UGREEN DP 1.4|Monitorkabel/Display Cable
10142|Anker|Anker 511|Ladegerät/Wall Charger
10143|UGREEN|UGREEN Revodok 105|USB-Hub/USB Hub
10144|Anker|Anker PowerCore 10000|Powerbank/Power Bank
10150|SanDisk|SanDisk Ultra Flair|USB-Stick/USB Stick
10151|SanDisk|SanDisk Extreme SDXC|Speicherkarte/Memory Card
10152|Samsung|Samsung T7 Shield|SSD/SSD
10153|SanDisk|SanDisk Extreme Portable|SSD/SSD
10154|Samsung|Samsung T9|SSD/SSD
10160|BOBOVR|BOBOVR Z6|VR-Brille fürs Handy/Phone VR Viewer
10162|Thrustmaster|Thrustmaster T3PA|Pedale/Pedals
10161|Thrustmaster|Thrustmaster T150|Lenkrad/Racing Wheel
10163|Meta|Meta Quest 3S|VR-Headset/VR Headset
10164|HTC|HTC VIVE Pro 2|VR-Headset/VR Headset
10170|UGREEN|UGREEN|Headset-Ständer/Headset Stand
10171|Yeelight|Yeelight Cube|Würfellampe/Cube Lamp
10115|Auralex|Auralex Studiofoam|Schallpaneele/Sound Panels
10173|Paladone|Paladone|On-Air-Schild/On Air Sign
10172|Govee|Govee Glide Hexa|Hexagon-Lichter/Hex Lights
10174|Philips Hue|Philips Hue Play|Lichtleisten/Light Bars
10250|Creality|Creality Ender-3 V3 SE|3D-Drucker/3D Printer
10251|Creality|Creality K1|3D-Drucker/3D Printer
10252|Bambu Lab|Bambu Lab P1S|3D-Drucker/3D Printer
";
    }
}
