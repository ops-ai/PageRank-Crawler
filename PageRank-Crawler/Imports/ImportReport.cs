namespace PageRank_Crawler.Imports;

internal static class ImportReport
{
    internal sealed record Field(
        string SourceKey,
        string Input,
        string Measurement,
        int Observations,
        string Availability
    );

    internal static IEnumerable<Field> Fields(ImportEvidence data)
    {
        Field Row(string key, string input, string? file, string measurement, int count) =>
            new(
                key,
                input,
                measurement,
                count,
                file == null ? "input not supplied"
                    : count == 0 ? "no matching observation"
                    : "observed"
            );
        Field Crux(string key, string measurement, Func<CruxObservation, bool> hasValue) =>
            Row(key, "CrUX", data.CruxFile, measurement, data.Crux.Count(hasValue));
        Field Registration(
            string key,
            string measurement,
            Func<RegistrationObservation, bool> hasValue
        ) => Row(key, "RDAP", data.RdapFile, measurement, data.Registrations.Count(hasValue));
        Field Merchant(string key, string measurement, Func<MerchantObservation, bool> hasValue) =>
            Row(
                key,
                "Owner merchant catalog",
                data.MerchantFile,
                measurement,
                data.Offers.Count(hasValue)
            );

        yield return Crux(
            "IndexingMobileVoltCoreWebVitals.cls",
            "p75 CLS, unitless",
            x => x.ClsP75.HasValue
        );
        yield return Crux(
            "IndexingMobileVoltCoreWebVitals.inp",
            "p75 INP, milliseconds",
            x => x.InpP75Ms.HasValue
        );
        yield return Crux(
            "IndexingMobileVoltCoreWebVitals.lcp",
            "p75 LCP, milliseconds",
            x => x.LcpP75Ms.HasValue
        );
        yield return Crux(
            "IndexingMobileVoltVoltPerDocData.desktopCwv",
            "desktop page association with a scoped CrUX record",
            x => x.FormFactor == "DESKTOP"
        );
        yield return Crux(
            "IndexingMobileVoltVoltPerDocData.mobileCwv",
            "phone page association with a scoped CrUX record",
            x => x.FormFactor == "PHONE"
        );
        yield return Registration(
            "PerDocData.domainAge",
            "whole elapsed days from observed event to retrieval",
            x => x.RegistryAgeDays.HasValue
        );
        yield return Registration(
            "RegistrationInfo.createdDate",
            "observed registration event date",
            x => x.EventDate.HasValue
        );
        yield return Merchant(
            "QualityShoppingShoppingAttachmentOffer.merchantAccountId",
            "authorized account ID for a known landing URL",
            KnownLanding
        );
        yield return Merchant(
            "QualityShoppingShoppingAttachmentOffer.merchantItemId",
            "authorized offer ID for a known landing URL",
            KnownLanding
        );
        yield return Merchant(
            "QualityShoppingShoppingAttachmentProduct.nonDisplayableDescription",
            "owner feed versus page meta description",
            x => x.DescriptionMatches.HasValue
        );
        yield return Merchant(
            "QualityShoppingShoppingAttachmentProduct.nonDisplayableTitle",
            "owner feed versus page title",
            x => x.TitleMatches.HasValue
        );
    }

    private static bool KnownLanding(MerchantObservation row) =>
        row.Coverage is not ("unmatched landing URL" or "ambiguous landing URL");
}
