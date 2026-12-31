namespace Pennywise.Core.Tests;

public sealed class BankWordsTests
{
    private const string Creditor = "NL00ZZZ000000000000";

    private static readonly string[] Household = ["Sam Voorbeeld", "Noor"];

    [Theory]
    [InlineData("KENMERK 1000001 Diverse verzekeringen Verzamelnr. 1000002 Vvd. 01-12-2026 TST01122026",
        "Diverse verzekeringen", "due 1 December")]
    [InlineData("Factuurnr: 12 AB3 Klantnr 99 Premie water", "Premie water", "")]
    [InlineData("PREMIE 1234 AB Voorbeeldstad BTW 21% € 3,47 A1B2C3", "Premie Voorbeeldstad", "")]
    [InlineData("Incassant ID NL00ZZZ000000000000 Machtiging MND-TEST-001", "Direct debit of NL00ZZZ000000000000", "")]
    [InlineData("1000001 / 2000002", "Direct debit of NL00ZZZ000000000000", "")]
    [InlineData("Referentienummer 1000001", "Direct debit of NL00ZZZ000000000000", "")]
    [InlineData("Referentienummer: 1000001 Premie water", "Premie water", "")]
    [InlineData("Referentienummer: AB-CDE12 Premie water", "Premie water", "")]
    [InlineData("Referentienr 1000001 Premie water", "Premie water", "")]
    [InlineData("Referentienr: 1000001 Premie water", "Premie water", "")]
    [InlineData("Kenmerknummer 1000001 Premie water", "Premie water", "")]
    [InlineData("Kenmerknummer: 1000001 Premie water", "Premie water", "")]
    [InlineData("Mandaatnummer 1000001 Premie water", "Premie water", "")]
    [InlineData("Mandaatnummer: 1000001 Premie water", "Premie water", "")]
    [InlineData("Machtigingsnummer 1000001 Premie water", "Premie water", "")]
    [InlineData("Machtigingsnummer: 1000001 Premie water", "Premie water", "")]
    [InlineData("IncassantID NL00ZZZ000000000000 Premie water", "Premie water", "")]
    [InlineData("IncassantID: NL00ZZZ000000000000 Premie water", "Premie water", "")]
    [InlineData("Referentieboek 1000001", "Referentieboek", "")]
    public void A_direct_debit_of_the_household_is_named_after_its_words(string text, string title, string line)
    {
        var read = BankWords.Of(DirectDebit("S. Voorbeeld", text), Household);

        Assert.Equal((title, line, text), (read.Title, read.Line, read.Original));
    }

    [Theory]
    [InlineData("Sam Voorbeeld", "Water")]
    [InlineData("Hr S Voorbeeld en Noor", "Water")]
    [InlineData("Hr S Voorbeeld en/of Mw Noor", "Water")]
    [InlineData("S. Voorbeeld", "Water")]
    [InlineData("S.A. Voorbeeld", "Water")]
    [InlineData("Voorbeeld", "Water")]
    [InlineData("T. Voorbeeld", "T. Voorbeeld")]
    [InlineData("Voorbeeld Water", "Voorbeeld Water")]
    [InlineData("Voorbeeld Schilders", "Voorbeeld Schilders")]
    public void Only_the_name_of_somebody_of_the_household_is_replaced(string name, string title) =>
        Assert.Equal(title, BankWords.Of(DirectDebit(name, "Water"), Household).Title);

    [Theory]
    [InlineData("S. Voorbeeld", "Water")]
    [InlineData("S.A. Voorbeeld", "Water")]
    [InlineData("Voorbeeld", "Voorbeeld")]
    public void A_transfer_is_of_the_household_by_initials_but_not_by_the_surname_alone(string name, string title) =>
        Assert.Equal(title, BankWords.Of(
            DirectDebit(name, "Water") with { Method = "Overboeking", Mandate = "", CreditorId = "" }, Household).Title);

    [Theory]
    [InlineData("Termijnbetaling. Kijk voor meer uitleg op https //voorbeeld.nl/uitleg", "Termijnbetaling")]
    [InlineData("Nota T/m meer info www.voorbeeld.nl", "Nota")]
    [InlineData("Nota https://voorbeeld.nl/uitleg?id=1", "Nota")]
    [InlineData("Nota voorbeeld.nl", "Nota")]
    [InlineData("Nota www. voorbeeld. nl/uitleg", "Nota")]
    [InlineData("Nota www.voor beeld.nl", "Nota")]
    [InlineData("Nota https: // www .voorbeeld .nl", "Nota")]
    [InlineData("Nota zie https://voorb", "Nota")]
    [InlineData("Nota kijk op www.voorb", "Nota")]
    [InlineData("Nota meer info www", "Nota")]
    [InlineData("Nota voor meer informatie: www.voorbeeld.nl", "Nota voor")]
    [InlineData("Nota (www.voorbeeld.nl)", "Nota")]
    [InlineData("Nota. Zie voor de voorwaarden www.voorbeeld.nl. Water", "Nota. Water")]
    [InlineData("Kijk voor uw verbruik in de app. Water", "Water")]
    [InlineData("Nota www.voorbeeld.nl voor meer informatie over uw nota. Water",
        "Nota voor meer informatie over uw nota. Water")]
    [InlineData("Kijk voor meer uitleg op https://voorbeeld.nl Termijnbetaling water", "Termijnbetaling water")]
    [InlineData("Zie voor specificatie bijlage huur december", "Zie voor specificatie bijlage huur december")]
    [InlineData("Nota meer info op: www.voorbeeld.nl", "Nota")]
    [InlineData("Nota more information at www.voorbeeld.nl", "Nota")]
    [InlineData("Nota see www.voorbeeld.nl", "Nota")]
    [InlineData("Nota ga naar www.voorbeeld.nl", "Nota")]
    [InlineData("Nota zie via www.voorbeeld.nl", "Nota")]
    [InlineData("Nota Meer informatie vindt u op www.voorbeeld.nl", "Nota Meer informatie vindt u op")]
    [InlineData("Termijnbetaling water Uw factuur staat op www.voorbeeld.nl",
        "Termijnbetaling water Uw factuur staat op")]
    [InlineData("Bezoek tandarts www.voorbeeld.nl", "Bezoek tandarts")]
    [InlineData("Check kunt u staan www.voorbeeld.nl", "Check kunt u staan")]
    [InlineData("Lees meer op www.voorbeeld.nl", "")]
    [InlineData("Kijk op www.voorbeeld.nl voor uw factuur", "Voor uw factuur")]
    [InlineData("Nota. Bekijk uw factuur op www.voorbeeld.nl", "Nota. Bekijk uw factuur op")]
    [InlineData("Meer info volgt", "Meer info volgt")]
    [InlineData("Nota voorbeeld.de", "Nota voorbeeld.de")]
    [InlineData("Levering buiten Nederland. EU bijdrage", "Levering buiten Nederland. eu bijdrage")]
    [InlineData("Levering uit Belgie . NL tarief", "Levering uit Belgie nl tarief")]
    [InlineData("Nota www.voorbeeld.de", "Nota")]
    [InlineData("Nota water.De termijn", "Nota water.De termijn")]
    [InlineData("Nota betaald.Info volgt", "Nota betaald.Info volgt")]
    [InlineData("WATER.DE TERMIJN", "Water.de termijn")]
    [InlineData("Huur eerste periode", "Huur eerste periode")]
    [InlineData("Nieuw adres", "Nieuw adres")]
    [InlineData("Nota periode: 01-12-2026", "Nota periode")]
    [InlineData("Nota periode 01-12-2026 t/m 31-12-2026", "Nota periode t/m")]
    [InlineData("Nota levering Adres", "Nota levering")]
    [InlineData("Nota levering ADRES", "Nota levering")]
    [InlineData("NOTA LEVERING PERIODE T/M", "Nota levering periode t/m")]
    [InlineData("Nota Periode: 01-12-2026 t/m 31-12-2026", "Nota Periode: t/m")]
    [InlineData("Nota Periode T/m", "Nota")]
    [InlineData("Adreswijziging", "Adreswijziging")]
    [InlineData("TermijnfactuurMRT", "Termijnfactuur mrt")]
    [InlineData("Termijnfactuur Voorbeeldmrt", "Termijnfactuur Voorbeeldmrt")]
    [InlineData("Abonnement AB?CDE12fGh3", "Abonnement")]
    [InlineData("Abonnement A4-formaat, klaar?", "Abonnement A4-formaat, klaar?")]
    [InlineData("Termijn#2 water", "Termijn#2 water")]
    [InlineData("Huur_dec26", "Huur_dec26")]
    [InlineData("Termijnbetaling. Info/vragen 0800-1234", "Termijnbetaling. Info/vragen")]
    [InlineData("Termijnbetaling. App/uitleg", "Termijnbetaling. App/uitleg")]
    [InlineData("Termijnbetaling. Shop/uitleg", "Termijnbetaling. Shop/uitleg")]
    [InlineData("Nota \"voorbeeld.nl\"", "Nota")]
    [InlineData("Nota 'www.voorbeeld.nl'", "Nota")]
    [InlineData("Nota <https://voorbeeld.nl/uitleg>", "Nota")]
    [InlineData("Nota [voorbeeld.nl]", "Nota")]
    [InlineData("HUUR EERSTE PERIODE", "Huur eerste periode")]
    [InlineData("NIEUW ADRES", "Nieuw adres")]
    [InlineData("NOTA PERIODE: 01-12-2026", "Nota periode")]
    [InlineData("Nota x.com", "Nota")]
    [InlineData("Nota m.voorbeeld.nl", "Nota")]
    [InlineData("Nota https://mijn .voorbeeld.nl", "Nota")]
    [InlineData("Nota mijn .voorbeeld.nl", "Nota mijn .voorbeeld.nl")]
    [InlineData("Huur eerste periode 2026", "Huur eerste periode")]
    [InlineData("Nieuw adres 1000001", "Nieuw adres")]
    [InlineData("Nieuw Adres 1234 AB", "Nieuw Adres")]
    [InlineData("LEVERING BUITEN NEDERLAND. EU BIJDRAGE", "Levering buiten nederland. eu bijdrage")]
    [InlineData("Nota www.voorbeeld.nl,Water", "Nota ,Water")]
    [InlineData("Nota voorbeeld.nl,Water", "Nota ,Water")]
    [InlineData("Nota voorbeeld.nl;Water", "Nota ;Water")]
    [InlineData("Nota www.voorbeeld.de,Water", "Nota ,Water")]
    [InlineData("Nota www. Water", "Nota Water")]
    [InlineData("Nota betaald.Net volgt", "Nota betaald.Net volgt")]
    [InlineData("Nota voorbeeld .nl/uitleg", "Nota voorbeeld .nl/uitleg")]
    [InlineData("Nota voorbeeld .nl", "Nota voorbeeld .nl")]
    [InlineData("Nota voorbeeld .com", "Nota voorbeeld .com")]
    [InlineData("Nota mijn.voorbeeld .nl", "Nota mijn.voorbeeld .nl")]
    [InlineData("Nota mijn.voorbeeld. nl", "Nota mijn.voorbeeld. nl")]
    [InlineData("Nota mijn.voorbeeld .nl/uitleg", "Nota mijn.voorbeeld .nl/uitleg")]
    [InlineData("Nota voorbeeld .be", "Nota voorbeeld .be")]
    [InlineData("Nota voorbeeld .de", "Nota voorbeeld .de")]
    [InlineData("Nota voorbeeld .net", "Nota voorbeeld .net")]
    [InlineData("Nota voorbeeld.nl#uitleg", "Nota")]
    [InlineData("Nota voorbeeld .nl?id=1", "Nota voorbeeld .nl?id=1")]
    [InlineData("Nota voorbeeld.DE/uitleg", "Nota voorbeeld.DE/uitleg")]
    [InlineData("Nota voorbeeld. nl", "Nota voorbeeld. nl")]
    [InlineData("Nota voorbeeld .eu", "Nota voorbeeld .eu")]
    [InlineData("Nota voorbeeld. org water", "Nota voorbeeld. org water")]
    [InlineData("Nota voorbeeld.nl?id=1", "Nota")]
    [InlineData("Nota voorbeeld.co.uk", "Nota voorbeeld.co.uk")]
    [InlineData("Nota voorbeeld.nl/uitleg", "Nota")]
    [InlineData("Betaling via www.voorbeeld.be. EU bijdrage", "Betaling via eu bijdrage")]
    [InlineData("NOTA PERIODE:", "Nota")]
    [InlineData("Nota periode:", "Nota")]
    public void Filler_of_the_bank_is_left_out_of_the_words_and_stays_in_the_original(string text, string words)
    {
        var payment = DirectDebit("S.A. Voorbeeld", text);

        Assert.Equal(words, BankWords.Words(payment));
        Assert.Equal(text, BankWords.Of(payment, Household).Original);
    }

    [Theory]
    [InlineData("S.A. Voorbeeld", "Termijnbetaling www.voorbeeld.nl", "Termijnbetaling")]
    [InlineData("S.A. Voorbeeld", "www.voorbeeld.nl", "Direct debit of NL00ZZZ000000000000")]
    [InlineData("S.A. Voorbeeld", "Lees meer op www.voorbeeld.nl", "Direct debit of NL00ZZZ000000000000")]
    [InlineData("Voorbeeldmrt", "https://voorbeeld.nl", "Voorbeeldmrt")]
    [InlineData("Voorbeeld Schilders", "Onderhoud", "Voorbeeld Schilders")]
    public void A_direct_debit_is_titled_after_filler_is_left_out(string name, string text, string title) =>
        Assert.Equal(title, BankWords.Of(DirectDebit(name, text), Household).Title);

    [Theory]
    [InlineData("Voorbeeld", true, "Water")]
    [InlineData("S. Voorbeeld", true, "Water")]
    [InlineData("S.A. Voorbeeld", true, "Water")]
    [InlineData("S.A. Voorbeeld", false, "Water")]
    [InlineData("S.B. Voorbeeld", false, "S.B. Voorbeeld")]
    [InlineData("T.A. Voorbeeld", false, "T.A. Voorbeeld")]
    public void A_person_with_two_first_names_is_recognised_by_initials_and_surname(
        string name, bool directDebit, string title)
    {
        var payment = DirectDebit(name, "Water");
        if (!directDebit)
            payment = payment with { Method = "Overboeking", Mandate = "", CreditorId = "" };

        Assert.Equal(title, BankWords.Of(payment, ["Sam Anna Voorbeeld"]).Title);
    }

    [Fact]
    public void A_shop_keeps_its_name_and_the_words_are_the_line()
    {
        var read = BankWords.Of(DirectDebit("Voorbeeld Markt", "Boodschappen 1000001"), Household);

        Assert.Equal(("Voorbeeld Markt", "Boodschappen"), (read.Title, read.Line));
    }

    [Fact]
    public void A_long_title_and_line_are_cut_at_a_word()
    {
        var words = string.Join(' ', Enumerable.Repeat("verzekering", 12));

        var read = BankWords.Of(DirectDebit("S. Voorbeeld", words), Household);

        Assert.Equal(string.Join(' ', Enumerable.Repeat("verzekering", 3)), read.Title[0..1].ToLowerInvariant() + read.Title[1..]);
        Assert.Equal(string.Join(' ', Enumerable.Repeat("verzekering", 6)), read.Line);
    }

    [Theory]
    [InlineData(12)]
    [InlineData(6)]
    public void A_long_line_keeps_the_whole_due_date(int repeats)
    {
        var words = string.Join(' ', Enumerable.Repeat("verzekering", repeats));
        var payment = DirectDebit("Voorbeeld Water", $"{words} Vvd. 01-12-2026");
        var line = $"Verzekering {string.Join(' ', Enumerable.Repeat("verzekering", 4))}, due 1 December";

        Assert.Equal(line, BankWords.Of(payment, Household).Line);
        Assert.Equal(line, BankWords.ShortWords(payment));
    }

    [Fact]
    public void A_long_creditor_id_stays_whole_in_the_title()
    {
        const string creditor = "XX00ZZZ0000000000000000000000000000";

        var read = BankWords.Of(DirectDebit("S. Voorbeeld", "1000001") with { CreditorId = creditor }, Household);

        Assert.Equal($"Direct debit of {creditor}", read.Title);
    }

    [Theory]
    [InlineData("MND-A", "MND-A-JAN", "Premie MND-A-JAN", "Premie")]
    [InlineData("MND-TEST-001", "HUUR", "Huurtoeslag HUUR", "Huurtoeslag")]
    public void The_longest_code_is_taken_out_first_and_only_as_a_whole_word(
        string mandate, string reference, string text, string words)
    {
        var payment = DirectDebit("Voorbeeld Water", text) with { Mandate = mandate, Reference = reference };

        Assert.Equal(words, BankWords.Words(payment));
        Assert.Equal(words, BankWords.WithoutCodes(text, BankWords.Codes(payment)));
    }

    [Theory]
    [InlineData("KENMERK 1000001", "")]
    [InlineData("BOX 12 KENMERK 1000001", "BOX 12")]
    [InlineData("Polisnr 1000001 Home", "Home")]
    [InlineData("Machtiging BOX 12", "Machtiging BOX 12")]
    [InlineData("Referentienummer 1000001 Home", "Home")]
    [InlineData("Referentienummer: 1000001 Home", "Home")]
    [InlineData("Referentienr 1000001 Home", "Home")]
    [InlineData("Referentienr: 1000001 Home", "Home")]
    [InlineData("Kenmerknummer 1000001 Home", "Home")]
    [InlineData("Kenmerknummer: 1000001 Home", "Home")]
    [InlineData("Mandaatnummer 1000001 Home", "Home")]
    [InlineData("Mandaatnummer: 1000001 Home", "Home")]
    [InlineData("Machtigingsnummer 1000001 Home", "Home")]
    [InlineData("Machtigingsnummer: 1000001 Home", "Home")]
    [InlineData("IncassantID 1000001 Home", "Home")]
    [InlineData("IncassantID: 1000001 Home", "Home")]
    [InlineData("Referentienummer: AB-CDE12 Home", "Home")]
    [InlineData("Referentieboek 1000001", "Referentieboek 1000001")]
    public void A_labelled_reference_is_taken_out_of_the_text_of_a_rule(string text, string words) =>
        Assert.Equal(words, BankWords.WithoutCodes(text, []));

    private static BankTransaction DirectDebit(string name, string text) => new(
        "NL00TEST0123456789", "T1", new DateOnly(2026, 12, 1), -20m, "NL00TEST0000000002", name, "Incasso", text,
        "MND-TEST-001", Creditor);
}
