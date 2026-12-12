using System.Buffers;
using System.Text;

namespace WSAS.Tests.Core.TestData;

internal sealed record StationFixtureGroup(string ExpectedCamelCase, string[] Variants);

internal static class StationFixtures
{
    public static readonly StationFixtureGroup[] AllGroups =
    [
        new("Hamburg", ["hamburg", "HAMBURG", "Hamburg", "hAmBuRg", "HaMbUrG", "hAMBURG"]),
        new("Berlin", ["berlin", "BERLIN", "Berlin", "bErLiN", "BeRlIn", "bERLIN"]),
        new("Munich", ["munich", "MUNICH", "Munich", "mUnIcH", "MuNiCh", "mUNICH"]),
        new("Cologne", ["cologne", "COLOGNE", "Cologne", "cOlOgNe", "CoLoGnE", "cOLOGNE"]),
        new("Frankfurt", ["frankfurt", "FRANKFURT", "Frankfurt", "fRaNkFuRt", "FrAnKfUrT", "fRANKFURT"]),
        new("Vienna", ["vienna", "VIENNA", "Vienna", "vIeNnA", "ViEnNa", "vIENNA"]),
        new("Zurich", ["zurich", "ZURICH", "Zurich", "zUrIcH", "ZuRiCh", "zURICH"]),
        new("Geneva", ["geneva", "GENEVA", "Geneva", "gEnEvA", "GeNeVa", "gENEVA"]),
        new("Basel", ["basel", "BASEL", "Basel", "bAsEl", "BaSeL", "bASEL"]),
        new("Paris", ["paris", "PARIS", "Paris", "pArIs", "PaRiS", "pARIS"]),
        new("Lyon", ["lyon", "LYON", "Lyon", "lYoN", "LyOn", "lYON"]),
        new("Marseille", ["marseille", "MARSEILLE", "Marseille", "mArSeIlLe", "MaRsEiLlE", "mARSEILLE"]),
        new("London", ["london", "LONDON", "London", "lOnDoN", "LoNdOn", "lONDON"]),
        new("Manchester", ["manchester", "MANCHESTER", "Manchester", "mAnChEsTeR", "MaNcHeStEr", "mANCHESTER"]),
        new("Edinburgh", ["edinburgh", "EDINBURGH", "Edinburgh", "eDiNbUrGh", "EdInBuRgH", "eDINBURGH"]),
        new("Dublin", ["dublin", "DUBLIN", "Dublin", "dUbLiN", "DuBlIn", "dUBLIN"]),
        new("Madrid", ["madrid", "MADRID", "Madrid", "mAdRiD", "MaDrId", "mADRID"]),
        new("Barcelona", ["barcelona", "BARCELONA", "Barcelona", "bArCeLoNa", "BaRcElOnA", "bARCELONA"]),
        new("Seville", ["seville", "SEVILLE", "Seville", "sEvIlLe", "SeViLlE", "sEVILLE"]),
        new("Lisbon", ["lisbon", "LISBON", "Lisbon", "lIsBoN", "LiSbOn", "lISBON"]),
        new("Porto", ["porto", "PORTO", "Porto", "pOrTo", "PoRtO", "pORTO"]),
        new("Rome", ["rome", "ROME", "Rome", "rOmE", "RoMe", "rOME"]),
        new("Milan", ["milan", "MILAN", "Milan", "mIlAn", "MiLaN", "mILAN"]),
        new("Naples", ["naples", "NAPLES", "Naples", "nApLeS", "NaPlEs", "nAPLES"]),
        new("Venice", ["venice", "VENICE", "Venice", "vEnIcE", "VeNiCe", "vENICE"]),
        new("Athens", ["athens", "ATHENS", "Athens", "aThEnS", "AtHeNs", "aTHENS"]),
        new("Prague", ["prague", "PRAGUE", "Prague", "pRaGuE", "PrAgUe", "pRAGUE"]),
        new("Warsaw", ["warsaw", "WARSAW", "Warsaw", "wArSaW", "WaRsAw", "wARSAW"]),
        new("Oslo", ["oslo", "OSLO", "Oslo", "oSlO", "OsLo", "oSLO"]),
        new("Stockholm", ["stockholm", "STOCKHOLM", "Stockholm", "sToCkHoLm", "StOcKhOlM", "sTOCKHOLM"]),
        new("Copenhagen", ["copenhagen", "COPENHAGEN", "Copenhagen", "cOpEnHaGeN", "CoPeNhAgEn", "cOPENHAGEN"]),
        new("Helsinki", ["helsinki", "HELSINKI", "Helsinki", "hElSiNkI", "HeLsInKi", "hELSINKI"]),
        new("Amsterdam", ["amsterdam", "AMSTERDAM", "Amsterdam", "aMsTeRdAm", "AmStErDaM", "aMSTERDAM"]),
        new("Brussels", ["brussels", "BRUSSELS", "Brussels", "bRuSsElS", "BrUsSeLs", "bRUSSELS"]),
        new("Tokyo", ["tokyo", "TOKYO", "Tokyo", "tOkYo", "ToKyO", "tOKYO"]),
        new("Osaka", ["osaka", "OSAKA", "Osaka", "oSaKa", "OsAkA", "oSAKA"]),
        new("Seoul", ["seoul", "SEOUL", "Seoul", "sEoUl", "SeOuL", "sEOUL"]),
        new("Beijing", ["beijing", "BEIJING", "Beijing", "bEiJiNg", "BeIjInG", "bEIJING"]),
        new("Shanghai", ["shanghai", "SHANGHAI", "Shanghai", "sHaNgHaI", "ShAnGhAi", "sHANGHAI"]),
        new("Cairo", ["cairo", "CAIRO", "Cairo", "cAiRo", "CaIrO", "cAIRO"]),
        new("Nairobi", ["nairobi", "NAIROBI", "Nairobi", "nAiRoBi", "NaIrObI", "nAIROBI"]),
        new("Sydney", ["sydney", "SYDNEY", "Sydney", "sYdNeY", "SyDnEy", "sYDNEY"]),
        new("Melbourne", ["melbourne", "MELBOURNE", "Melbourne", "mElBoUrNe", "MeLbOuRnE", "mELBOURNE"]),
        new("Auckland", ["auckland", "AUCKLAND", "Auckland", "aUcKlAnD", "AuCkLaNd", "aUCKLAND"]),
        new("Toronto", ["toronto", "TORONTO", "Toronto", "tOrOnTo", "ToRoNtO", "tORONTO"]),
        new("Vancouver", ["vancouver", "VANCOUVER", "Vancouver", "vAnCoUvEr", "VaNcOuVeR", "vANCOUVER"]),
        new("New York", ["new york", "NEW YORK", "New York", "nEw YoRk", "NeW yOrK", "nEW york"]),
        new("Los Angeles", ["los angeles", "LOS ANGELES", "Los Angeles", "lOs AnGeLeS", "LoS aNgElEs", "lOS angeles"]),
        new("San Francisco", ["san francisco", "SAN FRANCISCO", "San Francisco", "sAn FrAnCiScO", "SaN fRaNcIsCo", "sAN francisco"]),
        new("Chicago", ["chicago", "CHICAGO", "Chicago", "cHiCaGo", "ChIcAgO", "cHICAGO"]),
        new("New Orleans", ["new orleans", "NEW ORLEANS", "New Orleans", "nEw OrLeAnS", "NeW oRlEaNs", "nEW orleans"]),
        new("Las Vegas", ["las vegas", "LAS VEGAS", "Las Vegas", "lAs VeGaS", "LaS vEgAs", "lAS vegas"]),
        new("San Diego", ["san diego", "SAN DIEGO", "San Diego", "sAn DiEgO", "SaN dIeGo", "sAN diego"]),
        new("Salt Lake City", ["salt lake city", "SALT LAKE CITY", "Salt Lake City", "sAlT lAkE cItY", "SaLt LaKe CiTy", "sALT lake city"]),
        new("Rio De Janeiro", ["rio de janeiro", "RIO DE JANEIRO", "Rio De Janeiro", "rIo De JaNeIrO", "RiO dE jAnEiRo", "rIO de janeiro"]),
        new("Buenos Aires", ["buenos aires", "BUENOS AIRES", "Buenos Aires", "bUeNoS aIrEs", "BuEnOs AiReS", "bUENOS aires"]),
        new("Cape Town", ["cape town", "CAPE TOWN", "Cape Town", "cApE tOwN", "CaPe ToWn", "cAPE town"]),
        new("Mexico City", ["mexico city", "MEXICO CITY", "Mexico City", "mExIcO cItY", "MeXiCo CiTy", "mEXICO city"]),
        new("Hong Kong", ["hong kong", "HONG KONG", "Hong Kong", "hOnG kOnG", "HoNg KoNg", "hONG kong"]),
        new("Kuala Lumpur", ["kuala lumpur", "KUALA LUMPUR", "Kuala Lumpur", "kUaLa LuMpUr", "KuAlA lUmPuR", "kUALA lumpur"]),
        new("Addis Ababa", ["addis ababa", "ADDIS ABABA", "Addis Ababa", "aDdIs AbAbA", "AdDiS aBaBa", "aDDIS ababa"]),
        new("Dar Es Salaam", ["dar es salaam", "DAR ES SALAAM", "Dar Es Salaam", "dAr Es SaLaAm", "DaR eS sAlAaM", "dAR es salaam"]),
        new("Tel Aviv", ["tel aviv", "TEL AVIV", "Tel Aviv", "tEl AvIv", "TeL aViV", "tEL aviv"]),
        new("Alice Springs", ["alice springs", "ALICE SPRINGS", "Alice Springs", "aLiCe SpRiNgS", "AlIcE sPrInGs", "aLICE springs"]),
        new("Baton Rouge", ["baton rouge", "BATON ROUGE", "Baton Rouge", "bAtOn RoUgE", "BaToN rOuGe", "bATON rouge"]),
        new("St. John's", ["st. john's", "ST. JOHN'S", "St. John's", "sT. jOhN's", "St. JoHn'S", "sT. john's"]),
        new("O'hare", ["o'hare", "O'HARE", "O'hare", "o'HaRe", "O'hArE", "o'HARE"]),
        new("N'djamena", ["n'djamena", "N'DJAMENA", "N'djamena", "n'DjAmEnA", "N'dJaMeNa", "n'DJAMENA"]),
        new("L'aquila", ["l'aquila", "L'AQUILA", "L'aquila", "l'AqUiLa", "L'aQuIlA", "l'AQUILA"]),
        new("D'arcy", ["d'arcy", "D'ARCY", "D'arcy", "d'ArCy", "D'aRcY", "d'ARCY"]),
        new("Val-D'isère", ["val-d'isère", "VAL-D'ISÈRE", "Val-D'isère", "vAl-D'iSèRe", "VaL-d'IsÈrE", "vAL-d'isère"]),
        new("Côte D'ivoire", ["côte d'ivoire", "CÔTE D'IVOIRE", "Côte D'ivoire", "cÔtE d'IvOiRe", "CôTe D'iVoIrE", "cÔTE d'ivoire"]),
        new("Saint-John's-By-The-Sea", ["saint-john's-by-the-sea", "SAINT-JOHN'S-BY-THE-SEA", "Saint-John's-By-The-Sea", "sAiNt-JoHn'S-bY-tHe-SeA", "SaInT-jOhN's-By-ThE-sEa", "sAINT-john's-by-the-sea"]),
        new("St. Louis", ["st. louis", "ST. LOUIS", "St. Louis", "sT. lOuIs", "St. LoUiS", "sT. louis"]),
        new("St. Petersburg", ["st. petersburg", "ST. PETERSBURG", "St. Petersburg", "sT. pEtErSbUrG", "St. PeTeRsBuRg", "sT. petersburg"]),
        new("Ft. Lauderdale", ["ft. lauderdale", "FT. LAUDERDALE", "Ft. Lauderdale", "fT. lAuDeRdAlE", "Ft. LaUdErDaLe", "fT. lauderdale"]),
        new("Mt. Washington", ["mt. washington", "MT. WASHINGTON", "Mt. Washington", "mT. wAsHiNgToN", "Mt. WaShInGtOn", "mT. washington"]),
        new("Port-Au-Prince", ["port-au-prince", "PORT-AU-PRINCE", "Port-Au-Prince", "pOrT-aU-pRiNcE", "PoRt-Au-PrInCe", "pORT-au-prince"]),
        new("Stratford-Upon-Avon", ["stratford-upon-avon", "STRATFORD-UPON-AVON", "Stratford-Upon-Avon", "sTrAtFoRd-UpOn-AvOn", "StRaTfOrD-uPoN-aVoN", "sTRATFORD-upon-avon"]),
        new("Frankfurt-Am-Main", ["frankfurt-am-main", "FRANKFURT-AM-MAIN", "Frankfurt-Am-Main", "fRaNkFuRt-Am-MaIn", "FrAnKfUrT-aM-mAiN", "fRANKFURT-am-main"]),
        new("Baden-Baden", ["baden-baden", "BADEN-BADEN", "Baden-Baden", "bAdEn-BaDeN", "BaDeN-bAdEn", "bADEN-baden"]),
        new("Saint-Étienne", ["saint-étienne", "SAINT-ÉTIENNE", "Saint-Étienne", "sAiNt-ÉtIeNnE", "SaInT-éTiEnNe", "sAINT-étienne"]),
        new("Aix-En-Provence", ["aix-en-provence", "AIX-EN-PROVENCE", "Aix-En-Provence", "aIx-En-PrOvEnCe", "AiX-eN-pRoVeNcE", "aIX-en-provence"]),
        new("Clermont-Ferrand", ["clermont-ferrand", "CLERMONT-FERRAND", "Clermont-Ferrand", "cLeRmOnT-fErRaNd", "ClErMoNt-FeRrAnD", "cLERMONT-ferrand"]),
        new("Chalon-Sur-Saône", ["chalon-sur-saône", "CHALON-SUR-SAÔNE", "Chalon-Sur-Saône", "cHaLoN-sUr-SaÔnE", "ChAlOn-SuR-sAôNe", "cHALON-sur-saône"]),
        new("Zürich", ["zürich", "ZÜRICH", "Zürich", "zÜrIcH", "ZüRiCh", "zÜRICH"]),
        new("München", ["münchen", "MÜNCHEN", "München", "mÜnChEn", "MüNcHeN", "mÜNCHEN"]),
        new("Malmö", ["malmö", "MALMÖ", "Malmö", "mAlMö", "MaLmÖ", "mALMÖ"]),
        new("Göteborg", ["göteborg", "GÖTEBORG", "Göteborg", "gÖtEbOrG", "GöTeBoRg", "gÖTEBORG"]),
        new("Tromsø", ["tromsø", "TROMSØ", "Tromsø", "tRoMsØ", "TrOmSø", "tROMSØ"]),
        new("Reykjavík", ["reykjavík", "REYKJAVÍK", "Reykjavík", "rEyKjAvÍk", "ReYkJaVíK", "rEYKJAVÍK"]),
        new("Kraków", ["kraków", "KRAKÓW", "Kraków", "kRaKóW", "KrAkÓw", "kRAKÓW"]),
        new("Łódź", ["łódź", "ŁÓDŹ", "Łódź", "łÓdŹ", "ŁóDź", "łÓDŹ"]),
        new("Wrocław", ["wrocław", "WROCŁAW", "Wrocław", "wRoCłAw", "WrOcŁaW", "wROCŁAW"]),
        new("São Paulo", ["são paulo", "SÃO PAULO", "São Paulo", "sÃo PaUlO", "SãO pAuLo", "sÃO paulo"]),
        new("Bogotá", ["bogotá", "BOGOTÁ", "Bogotá", "bOgOtÁ", "BoGoTá", "bOGOTÁ"]),
        new("Montréal", ["montréal", "MONTRÉAL", "Montréal", "mOnTrÉaL", "MoNtRéAl", "mONTRÉAL"]),
        new("Brașov", ["brașov", "BRAȘOV", "Brașov", "bRaȘoV", "BrAșOv", "bRAȘOV"]),
        new("Київ", ["київ", "КИЇВ", "Київ", "кИїВ", "КиЇв", "кИЇВ"]),
        new("Αθήνα", ["αθήνα", "ΑΘΉΝΑ", "Αθήνα", "αΘήΝα", "ΑθΉνΑ", "αΘΉΝΑ"]),
        new("東京 Station", ["東京 station", "東京 STATION", "東京 Station", "東京 sTaTiOn", "東京 StAtIoN", "東京 sTATION"]),
        new("さっぽろ Park", ["さっぽろ park", "さっぽろ PARK", "さっぽろ Park", "さっぽろ pArK", "さっぽろ PaRk", "さっぽろ pARK"]),
        new("サッポロ North", ["サッポロ north", "サッポロ NORTH", "サッポロ North", "サッポロ nOrTh", "サッポロ NoRtH", "サッポロ nORTH"]),
        new("ニューヨーク Bay", ["ニューヨーク bay", "ニューヨーク BAY", "ニューヨーク Bay", "ニューヨーク bAy", "ニューヨーク BaY", "ニューヨーク bAY"]),
        new("广州 South", ["广州 south", "广州 SOUTH", "广州 South", "广州 sOuTh", "广州 SoUtH", "广州 sOUTH"]),
        new("臺北 Harbor", ["臺北 harbor", "臺北 HARBOR", "臺北 Harbor", "臺北 hArBoR", "臺北 HaRbOr", "臺北 hARBOR"]),
    ];

    public static ReadOnlySequence<byte> CreateChunkedSequence(string text, int segmentSize)
        => CreateChunkedSequence(Encoding.UTF8.GetBytes(text), segmentSize);

    public static ReadOnlySequence<byte> CreateChunkedSequence(byte[] data, int segmentSize)
    {
        if (data.Length == 0)
        {
            return ReadOnlySequence<byte>.Empty;
        }

        if (segmentSize >= data.Length)
        {
            return new ReadOnlySequence<byte>(data);
        }

        var segments = new List<byte[]>();
        for (int offset = 0; offset < data.Length; offset += segmentSize)
        {
            int len = System.Math.Min(segmentSize, data.Length - offset);
            segments.Add(data.AsSpan(offset, len).ToArray());
        }

        return CreateMultiSegmentSequence(segments);
    }

    public static ReadOnlySequence<byte> CreateMultiSegmentSequence(params IReadOnlyList<byte[]> segments)
    {
        if (segments.Count == 0)
        {
            return ReadOnlySequence<byte>.Empty;
        }

        if (segments.Count == 1)
        {
            return new ReadOnlySequence<byte>(segments[0]);
        }

        TestSegment first = new(segments[0]);
        TestSegment current = first;
        for (int i = 1; i < segments.Count; i++)
        {
            current = current.Append(segments[i]);
        }

        return new ReadOnlySequence<byte>(first, 0, current, current.Memory.Length);
    }

    private sealed class TestSegment : ReadOnlySequenceSegment<byte>
    {
        public TestSegment(ReadOnlyMemory<byte> memory)
        {
            Memory = memory;
        }

        public TestSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new TestSegment(memory)
            {
                RunningIndex = RunningIndex + Memory.Length
            };
            Next = next;
            return next;
        }
    }
}
