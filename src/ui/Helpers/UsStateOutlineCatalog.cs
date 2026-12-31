using System.Windows.Media;

namespace WindPark.UI.Helpers;

public sealed record UsStateIconInfo(
    string PostalCode,
    Geometry OutlineGeometry,
    bool IsStateOutline);

/// <summary>
/// Provides crisp, uniformly normalized (36x36), frozen vector outline icons for all 50 US states
/// plus Puerto Rico (derived from public-domain US Census 20m boundaries), and a 2.5D wind turbine
/// and pad emblem for empty save slots.
/// </summary>
public static class UsStateOutlineCatalog
{
    public static readonly Geometry NewPlantEmblemGeometry = ParseFrozen(
        "M 18,4 L 18,14 M 18,14 L 9.5,19.5 M 18,14 L 26.5,19.5 M 18,14 L 18,28 M 14.5,28 L 21.5,28 M 6,29 L 18,24 L 30,29 L 18,33 Z");

    private static readonly UsStateIconInfo FallbackIcon = new("WP", NewPlantEmblemGeometry, false);

    private static readonly Dictionary<string, UsStateIconInfo> ByPostalCode = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AK"] = new("AK", ParseFrozen(
            "M 19.1,5.7 L 24.8,6.7 L 24.8,22.3 L 26.4,22.2 L 27.7,24.6 L 29.4,23.1 L 32.4,28.4 L 33.9,29.2 L 33.7,31.2 L 32.2,30.1 L 29.6,24.1 L 29.7,25.8 L 28.2,24.5 L 28.5,25.7 L 25.8,23.6 L 26,22.7 L 20,22.4 L 19.9,21 L 18.7,21.1 L 18.9,22.8 L 15.9,24.2 L 16,21.6 L 17.4,21.1 L 16.6,20.6 L 13.7,23.8 L 14.4,24.6 L 13.7,25.7 L 10.1,29.5 L 4.7,32 L 7.3,29.6 L 8.6,29.8 L 11.3,24.9 L 10,24.6 L 9.7,25.4 L 8.5,24.3 L 7.3,25.2 L 6.9,22.6 L 5.3,23 L 3.7,20.3 L 5.1,17.4 L 8.2,16.4 L 7.8,14.6 L 4.6,15.4 L 2,13.5 L 5.1,11.8 L 5.6,12.7 L 7.9,12.2 L 3.2,8.9 L 3.6,8 L 5.5,7.8 L 7.3,5.6 L 11.7,3.9 L 12.2,4.8 L 13,4.2 Z"), true), // Alaska
        ["AL"] = new("AL", ParseFrozen(
            "M 14.1,2 L 24.1,2.1 L 25.1,7.9 L 26.5,16.4 L 27.2,18.3 L 27.8,19.4 L 27.6,20 L 28.2,20.4 L 27.3,21.3 L 27.3,22.1 L 26.8,23.3 L 27.6,28.9 L 24.8,28.9 L 12.7,28.9 L 12.6,29.8 L 13.8,31.1 L 13.6,32.2 L 14.1,32.8 L 13.2,33.8 L 12.4,34 L 11,32.9 L 10.8,31.2 L 10.4,31.1 L 9.9,32.3 L 9.7,33.5 L 8.2,33.2 L 7.8,22.9 L 9.1,10.1 L 9.9,2.7 L 9.3,2 Z"), true), // Alabama
        ["AR"] = new("AR", ParseFrozen(
            "M 2.9,4.1 L 31.2,4.1 L 31.8,5.6 L 30.8,6.6 L 29.8,8.1 L 34,8.1 L 33.8,9.6 L 32.8,10 L 32.6,11.2 L 31.4,12.5 L 31.5,14.4 L 30.8,15.8 L 30.2,16.1 L 30.6,16.8 L 28.4,19.1 L 28.5,20.6 L 27.3,21.1 L 27.4,21.6 L 26,22.9 L 26.4,23.8 L 25.2,25 L 24.2,27.5 L 25.3,28.5 L 24.7,29.2 L 25.1,30.9 L 24.6,31.9 L 8.6,31.8 L 5.8,31.8 L 5.8,27.6 L 4.8,27.2 L 3.5,27.6 L 2.9,26.9 L 3.2,12.9 L 2,4.1 Z"), true), // Arkansas
        ["AZ"] = new("AZ", ParseFrozen(
            "M 31.4,2 L 31.4,34 L 22,34 L 16.5,31.9 L 4.6,27.5 L 5,26.2 L 5.9,26 L 6.2,25.5 L 5.9,24.4 L 5.3,24.4 L 5,22.3 L 5.9,21.5 L 6.1,20.7 L 5.9,19.3 L 7.7,17.2 L 5.4,14 L 4.9,7.1 L 6.6,6.9 L 7.2,7.6 L 7.7,7.5 L 8.1,6.6 L 8.1,2 L 24.6,2 Z"), true), // Arizona
        ["CA"] = new("CA", ParseFrozen(
            "M 7.3,2 L 16,2.1 L 16,7.9 L 16,12.2 L 30.6,25.7 L 31.9,28 L 30.3,31.1 L 30.9,33.3 L 23.8,34 L 22.9,31.4 L 20.3,29.9 L 20.4,29.6 L 19.9,28.9 L 14.3,27.1 L 14.3,25.3 L 10.9,21.2 L 10.8,19 L 9.5,18.1 L 9.5,15 L 9.3,15.2 L 9.2,15.8 L 8.7,15.9 L 8.1,15.4 L 5.9,12.3 L 5.6,9.4 L 4.9,8.4 L 4.2,7.9 L 5,3.9 L 4.6,2 Z"), true), // California
        ["CO"] = new("CO", ParseFrozen(
            "M 7.2,6.2 L 34,6.2 L 34,12.1 L 34,29.8 L 2.1,29.7 L 2,6.3 Z"), true), // Colorado
        ["CT"] = new("CT", ParseFrozen(
            "M 13.2,6.5 L 34,6.8 L 34,7.2 L 34,20.3 L 33,22.4 L 31.5,22 L 24.3,23.7 L 15.6,23.2 L 11.9,26.3 L 7.9,27.2 L 3.2,29.8 L 2,27.2 L 6.1,24.8 L 4.9,23 L 6,6.2 Z"), true), // Connecticut
        ["DE"] = new("DE", ParseFrozen(
            "M 18,2.6 L 16.4,5.4 L 14.5,7 L 14.9,10.6 L 17.6,14.1 L 18.2,19.8 L 22.1,25.7 L 23.8,26 L 24.6,34 L 13,33.7 L 11.4,4.5 L 14.4,2 Z"), true), // Delaware
        ["FL"] = new("FL", ParseFrozen(
            "M 11,3.9 L 13.1,3.9 L 13.6,5.3 L 19.4,5.6 L 24.8,6 L 25,7 L 25.9,4.7 L 26.9,5.1 L 28.1,5.3 L 34,24.1 L 34,25.2 L 33.5,29.1 L 32,31.7 L 29.6,32.1 L 28.4,28.7 L 27.7,28.3 L 27.1,28.6 L 25.5,23.7 L 24.7,24.2 L 23.3,21.6 L 22.8,21 L 24.1,19.1 L 23.2,19.2 L 22.7,19.8 L 22.1,18.8 L 22.9,16.2 L 23,14 L 18.8,9.3 L 17.2,8.2 L 11.8,10.2 L 11.8,9.6 L 11.4,9 L 9.2,7.6 L 7.6,7 L 2.5,7.4 L 3.1,6.7 L 2.1,3.9 Z"), true), // Florida
        ["GA"] = new("GA", ParseFrozen(
            "M 18.8,2 L 17.6,3.5 L 17.5,4.2 L 19.4,5.7 L 20,5.5 L 22,9.3 L 28.2,15.7 L 28.6,16.9 L 28.6,18.3 L 29.4,18.8 L 30.3,20.7 L 30.4,21.8 L 31.7,22.5 L 28.7,28.6 L 28.5,31.6 L 26.9,31.3 L 25.5,30.8 L 25,31.3 L 25.2,32.6 L 25,34 L 24.3,34 L 24,32.5 L 16.5,32 L 8.6,31.5 L 7.8,29.5 L 7.2,27.7 L 7.6,25.8 L 7,23.8 L 7.5,22.6 L 7.5,21.7 L 8.5,20.9 L 7.8,20.5 L 8,19.8 L 7.4,18.7 L 6.7,16.8 L 5.3,8 L 4.3,2.1 Z"), true), // Georgia
        ["HI"] = new("HI", ParseFrozen(
            "M 28.7,29.3 L 27.1,28.7 L 26.8,28.1 L 27,26.6 L 25.9,23.9 L 26.8,23 L 27.4,21.8 L 27,21 L 27.1,20.2 L 28.9,21.2 L 30.9,21.9 L 32.2,23 L 32.2,23.9 L 34,25.4 L 32.9,26.6 L 30.9,27.1 L 29.4,28 Z M 22.5,15 L 23.3,15.9 L 24.2,15.5 L 26.3,16.6 L 26,17.6 L 23.9,18.1 L 23.4,17.9 L 23.3,16.7 L 22.2,16.4 L 21.8,15.7 Z M 20,13.7 L 19.3,14.4 L 17.8,14.4 L 18.3,13.6 Z M 13.7,10.3 L 14.4,12 L 14.1,12.9 L 12.7,13.1 L 11.8,11.1 L 12.6,11.1 Z M 3.9,6.7 L 4.7,6.8 L 5,7.5 L 4.8,8.5 L 4.1,9.1 L 2,8.3 L 2.2,7.2 Z"), true), // Hawaii
        ["IA"] = new("IA", ParseFrozen(
            "M 28,7.7 L 28.7,7.7 L 28.8,8.6 L 29.5,9.3 L 28.9,10.1 L 29.1,11.6 L 29.4,12.6 L 31.2,13.4 L 34,17.6 L 33,20.3 L 31.5,21.2 L 29.5,21.5 L 29.2,22.6 L 30,23.6 L 29.9,24.8 L 29.3,25.4 L 29.2,26.4 L 27.8,27.2 L 27.7,28.3 L 27.2,28.1 L 26.2,26.8 L 6.3,27 L 4.5,17.8 L 2,12.9 L 3,10.2 L 2.2,7.8 L 2.9,7.7 Z"), true), // Iowa
        ["ID"] = new("ID", ParseFrozen(
            "M 11.9,2 L 11.9,6.7 L 12.9,8 L 13,9.2 L 16.5,12.8 L 17.4,12.8 L 16.7,17.7 L 17.4,18.2 L 18.2,17.6 L 18.5,17.1 L 19.1,17.5 L 20.2,20.9 L 20.6,21.3 L 21.2,21.3 L 21.7,22.8 L 22,23 L 24.1,22.2 L 26.1,22.3 L 26.8,21.4 L 27.3,22.2 L 27.9,22.7 L 27.9,34 L 8.8,34 L 8.8,25.6 L 9.2,24.1 L 8.1,23 L 10.6,17.5 L 8.7,14.1 L 8.7,2 Z"), true), // Idaho
        ["IL"] = new("IL", ParseFrozen(
            "M 12.9,2 L 21.2,2.1 L 25.6,2.1 L 26.8,6.6 L 27,23.6 L 24.9,26.5 L 24.4,31.1 L 22.6,31.7 L 22.3,33.5 L 20.6,32.6 L 20.1,32.7 L 18.9,33.9 L 17.9,29.9 L 14.2,26.9 L 15.3,23.2 L 12.8,22.7 L 12.5,20.8 L 9.1,16.3 L 9.5,13.3 L 11.5,11.2 L 11.1,8.3 L 12.8,8.1 L 14.2,7.3 L 14.4,6.4 L 15,6.1 L 15.1,4.9 L 15,4.2 Z"), true), // Illinois
        ["IN"] = new("IN", ParseFrozen(
            "M 20.8,2 L 28.2,2 L 28.1,23.4 L 27.6,23.8 L 28.1,26 L 27,26 L 25.9,26.8 L 24.3,26.4 L 24.3,28 L 21.8,30.1 L 21.2,32.1 L 20.5,32.6 L 19,31.9 L 18.8,31 L 17.4,32 L 17.5,32.9 L 16.1,33.2 L 15.7,32.4 L 14.1,33.2 L 13.6,34 L 10.7,32.5 L 8,33.9 L 8.5,30.1 L 9.2,29.9 L 11.3,26 L 11.2,24.6 L 10.4,22.9 L 11.1,21.4 L 11.2,2.4 L 11.8,2.9 L 13.7,2.9 L 15.5,2 Z"), true), // Indiana
        ["KS"] = new("KS", ParseFrozen(
            "M 2.6,9.7 L 31,9.7 L 31.4,10.2 L 32.8,10.6 L 31.9,12.2 L 32.4,12.8 L 33.1,14.1 L 34,14.3 L 34,26.3 L 10.5,26.3 L 2,26.3 L 2,9.7 Z"), true), // Kansas
        ["KY"] = new("KY", ParseFrozen(
            "M 25.7,12.7 L 26.7,13.5 L 30,12.8 L 31.7,17.3 L 34,19.4 L 29,23.7 L 26.7,24.5 L 26.6,24.6 L 7.8,24.1 L 7.9,25.1 L 2.5,25 L 2,25.1 L 3.7,21.2 L 4.2,21.1 L 5.7,22 L 8.4,17.5 L 9.5,17.4 L 9.8,17 L 11.8,18.1 L 12.2,17.5 L 13.3,17 L 13.6,17.5 L 14.5,17.3 L 14.4,16.7 L 15.4,16 L 15.6,16.6 L 16.5,17.1 L 19.1,12.9 L 21.8,12.6 L 21.4,11.2 L 21.8,10.9 L 23.4,10.9 L 24.3,12 L 24.4,12.5 Z"), true), // Kentucky
        ["LA"] = new("LA", ParseFrozen(
            "M 4.7,3.2 L 20.3,3.4 L 21.4,9.1 L 18.1,13.4 L 17.3,18.1 L 29.3,18.1 L 28.6,20.5 L 30.7,24.1 L 28.8,25.1 L 28.7,25.9 L 30.2,26.3 L 30.9,25.2 L 32.2,26.3 L 32.1,27.3 L 31.3,27.7 L 29.9,27.3 L 30.1,28 L 29.6,29 L 34,31.5 L 33,32.8 L 28.6,30.5 L 28.6,29.3 L 27.5,29.7 L 27.5,30.7 L 27,31.7 L 24.1,30.7 L 23.6,31.9 L 22.6,32.2 L 17.9,28.9 L 17.4,27.4 L 15.7,27.6 L 15.7,26.7 L 13,28.9 L 7.2,27.1 L 3.7,27.5 L 3.3,27.8 L 4,21.2 L 4.6,20.5 L 5.3,18.6 L 3.4,12.4 L 2,10.8 L 2,3.2 Z"), true), // Louisiana
        ["MA"] = new("MA", ParseFrozen(
            "M 25.2,9.6 L 26.1,9.8 L 26.4,11.9 L 26,13.6 L 24.6,15.2 L 24.6,17.1 L 26.5,17.3 L 28.6,22.6 L 31.1,23.8 L 34,22.6 L 33.4,24.3 L 29.1,25.7 L 27.5,25.8 L 26.6,24.7 L 23.4,26.4 L 22.7,24.2 L 22.5,23.8 L 21.5,23 L 21,20.1 L 2.2,19.7 L 2,19.3 L 4.2,11.3 L 11.4,11.5 L 21.8,11.9 L 22.8,10.8 Z"), true), // Massachusetts
        ["MD"] = new("MD", ParseFrozen(
            "M 2.1,9.6 L 28.7,9.6 L 29.3,21.3 L 34,21.4 L 32.6,25.3 L 28,26.4 L 28,24.9 L 27.4,24.3 L 28.2,23.6 L 27.1,22.1 L 26.8,22.7 L 25.3,22.6 L 25.1,14.9 L 25.9,13.2 L 27.1,12.9 L 27.3,11.1 L 24.5,13.4 L 23.1,18.4 L 24.5,25 L 22.9,23.5 L 20.5,22.8 L 19.8,21.4 L 18.5,22.2 L 17.9,21.1 L 20.6,17.3 L 16.6,15.6 L 16.6,14.2 L 15.8,13.5 L 14.7,13.3 L 13.9,10.7 L 12.7,10.7 L 11.5,9.9 L 9.3,11.5 L 7.2,10.9 L 2,14.4 Z"), true), // Maryland
        ["ME"] = new("ME", ParseFrozen(
            "M 9.4,34 L 8,31.9 L 7.7,22.4 L 7.5,17.7 L 9.7,16.7 L 11,14.5 L 13,7.6 L 17,2 L 18.7,4.1 L 22.1,2.8 L 23.5,3.9 L 24.4,4.9 L 24.4,13 L 24.3,15 L 26.1,15.5 L 25.9,17.8 L 26.7,19 L 27.6,18.7 L 28.5,21.3 L 23.1,24.8 L 22.7,23.7 L 22.2,23.6 L 22.4,24.8 L 21.2,25.3 L 20.9,24.4 L 20.4,24.9 L 19.1,24.9 L 19,23.8 L 18.2,24 L 17.8,26.8 L 13.9,29.2 L 13.1,29 L 12.9,28.2 Z"), true), // Maine
        ["MI"] = new("MI", ParseFrozen(
            "M 29.6,33.8 L 16.4,33.6 L 18.2,30.9 L 18.6,29.8 L 18.8,28.3 L 18.7,26.7 L 17.6,23.4 L 18.6,17.4 L 21.1,14.9 L 21.1,16.9 L 21.5,17 L 22,16 L 22,14.3 L 22.3,13.9 L 23.4,13.6 L 23.1,12.4 L 23.8,11.4 L 26.6,12.1 L 27.1,12.9 L 29.4,13.7 L 30.1,14.8 L 29.6,15.5 L 30.1,16.3 L 30.3,17.2 L 30,19.3 L 28.1,21.3 L 27.6,22.5 L 27.8,23 L 28.7,23.5 L 29.5,22.8 L 30.3,21.3 L 31.7,20.8 L 32.3,21.2 L 32.7,22 L 33.6,26.9 L 33.2,28.9 L 32.6,29.2 L 32.6,28.5 L 32.1,28.7 Z M 13.4,15.1 L 11.4,10.5 L 3.5,8.2 L 3.1,7.3 L 2.4,6.9 L 7.9,4.6 L 11.1,2 L 12,2.4 L 10.1,5.7 L 10.8,4.9 L 12.2,5 L 13.2,5.6 L 14.2,7.1 L 16.9,7.7 L 19,6.4 L 23.3,5.9 L 23.4,7.4 L 26.9,7.1 L 27,9.1 L 27.5,9.9 L 29.5,10.2 L 24.9,9.8 L 24.5,10.4 L 24.7,10.9 L 21.6,9.5 L 17,11.7 L 17.1,11 L 16.6,10.9 Z"), true), // Michigan
        ["MN"] = new("MN", ParseFrozen(
            "M 23.2,16.6 L 22.9,16.3 L 22.2,16.8 L 22.2,20 L 20.1,21.9 L 20,22.7 L 20.4,22.8 L 20.9,23.5 L 20.3,27.2 L 25.4,31.3 L 26.2,34 L 25.6,34 L 6.8,34 L 6.8,24.2 L 5.9,23.6 L 5.3,22.6 L 6.3,21.4 L 6.4,20.8 L 6.2,18.6 L 5.8,18 L 5.5,16.8 L 5.3,11.7 L 4.5,9.8 L 4.2,8.8 L 3.9,4.1 L 11.6,4.1 L 11.6,2 L 12.3,2.1 L 13.7,5.6 L 16.5,6.1 L 16.6,6.7 L 19.6,6.1 L 21.4,7.1 L 21.9,8.3 L 22.1,7.8 L 23.1,7.6 L 24.9,9.3 L 27.6,8.2 L 27.9,9 L 32.1,9.5 L 28,11.6 L 22.9,16.1 Z"), true), // Minnesota
        ["MO"] = new("MO", ParseFrozen(
            "M 21,3.8 L 23,5.2 L 22.6,6.1 L 22.6,7.4 L 23.2,9.2 L 24.7,10.8 L 26.3,12.1 L 26.6,14.2 L 29.3,14.7 L 28.1,18.6 L 32.2,21.8 L 32.2,24.3 L 33.2,26.1 L 34,26.1 L 33.6,28.6 L 32.9,28.4 L 32,29.1 L 32.1,30.7 L 31.1,32.2 L 28,32.2 L 28.8,31.1 L 29.5,30.3 L 29.1,29.1 L 8.2,29.1 L 7.5,29.1 L 7.5,26 L 7.6,12.8 L 6.5,12.5 L 5.8,11 L 5.2,10.4 L 6.3,8.6 L 4.7,8.1 L 2,4 Z"), true), // Missouri
        ["MS"] = new("MS", ParseFrozen(
            "M 25.8,2 L 27.3,2 L 27.9,2.7 L 27.1,10 L 25.8,22.6 L 26.2,32.8 L 23.7,32.5 L 19.9,34 L 18.1,30.8 L 18.7,28.6 L 8.1,28.6 L 8.9,24.3 L 9.4,24.4 L 9.8,22.9 L 11.1,22 L 11.7,20.5 L 11.6,18.5 L 10.8,17.7 L 10.9,16.3 L 11.3,16 L 10.9,13 L 11.3,12.4 L 10.4,11.5 L 11.3,9.5 L 12.3,8.4 L 11.9,7.7 L 14.1,5.8 L 14,4.5 L 15.9,2.6 L 15.5,2 Z"), true), // Mississippi
        ["MT"] = new("MT", ParseFrozen(
            "M 34,9.2 L 34,24.5 L 15.3,24.5 L 15.3,26.5 L 14.8,26.1 L 14.4,25.4 L 13.8,26.2 L 10.4,26.8 L 10.1,26.6 L 9.8,25.4 L 9.2,25.3 L 8.9,25 L 8,22.2 L 7.5,21.8 L 7.2,22.2 L 6.6,22.8 L 6,22.4 L 6.6,18.2 L 5.8,18.2 L 2.9,15.2 L 2.9,14.2 L 2,13.1 L 2,9.2 Z"), true), // Montana
        ["NC"] = new("NC", ParseFrozen(
            "M 14.4,11.9 L 33.4,11.9 L 33.9,13.7 L 32.8,13.6 L 30.4,14.7 L 33.8,14.7 L 34,15.8 L 32.4,17.5 L 31.1,17.6 L 30.9,18.3 L 31.5,19.1 L 31.9,19.3 L 31.1,20.5 L 28.4,20.8 L 27.2,21.7 L 26.1,22.8 L 25.6,24.3 L 24.8,23.9 L 23.5,24.2 L 19.3,19.9 L 15.1,19.8 L 14.2,18.3 L 9.6,18.1 L 6.5,19 L 4.6,19.1 L 2,19 L 2.1,18 L 4,16.4 L 6.9,15.5 L 7.7,14.4 L 8.3,14.1 L 8.4,14.6 L 9.8,13.7 L 10.5,13.9 L 11,13 L 11.7,12.8 L 11.8,11.7 Z"), true), // North Carolina
        ["ND"] = new("ND", ParseFrozen(
            "M 31.1,8.3 L 34,27.7 L 2,27.6 L 2,15.5 L 2,8.3 Z"), true), // North Dakota
        ["NE"] = new("NE", ParseFrozen(
            "M 4.7,10.6 L 10.9,10.7 L 22.3,10.7 L 22.4,10.9 L 24.3,11.8 L 27,11.4 L 28.9,12.3 L 31,15.7 L 31.9,21.8 L 34,25.4 L 9.9,25.4 L 9.3,25.4 L 9.3,20.4 L 2,20.4 L 2,10.6 Z"), true), // Nebraska
        ["NH"] = new("NH", ParseFrozen(
            "M 22.8,2 L 23.2,9.9 L 23.8,26.1 L 26.1,29.6 L 25.1,31.8 L 24.3,31.6 L 21.9,32.9 L 20.9,34 L 10.6,33.6 L 9.9,32.7 L 10,30.8 L 10.7,30.2 L 10.6,28.4 L 11.3,23.2 L 14.4,17.1 L 14.4,14 L 17.3,12.9 L 18.8,10.8 L 18,8.8 L 19.2,6.8 L 19.1,5.6 L 20.3,2.4 L 22.4,2.7 Z"), true), // New Hampshire
        ["NJ"] = new("NJ", ParseFrozen(
            "M 23.1,5 L 26.6,6.9 L 25.3,10.8 L 23.6,11.7 L 22.7,13.8 L 25.5,14.8 L 25.8,16.4 L 24.5,23.6 L 21.3,29 L 19.2,30.6 L 17.3,34 L 16.4,31.8 L 13.4,30.7 L 9.7,27.7 L 9.5,25.7 L 9.4,25.4 L 10,24.7 L 11,23 L 13.7,21.9 L 13.9,20.9 L 17.1,18.7 L 17.6,17.5 L 14.6,14.7 L 14.5,13 L 13.2,12.6 L 13.1,11 L 14.7,8.7 L 13.8,7.3 L 18.4,2 Z"), true), // New Jersey
        ["NM"] = new("NM", ParseFrozen(
            "M 11.5,2 L 32.1,2 L 31.8,30.2 L 15.2,30.2 L 15.1,30.8 L 15.7,31.4 L 7.8,31.4 L 7.8,34 L 3.9,34 L 3.9,2 Z"), true), // New Mexico
        ["NV"] = new("NV", ParseFrozen(
            "M 18,2 L 28.8,2 L 28.7,24.9 L 28.7,28.5 L 28.4,29.3 L 26.2,29 L 26.6,34 L 7.2,15.7 L 7.3,9.9 L 7.2,2 L 12,2.1 Z"), true), // Nevada
        ["NY"] = new("NY", ParseFrozen(
            "M 28.8,5.3 L 29,8.6 L 28.9,9.7 L 28.4,10.8 L 29.2,13.8 L 29.1,17.7 L 29.1,18.2 L 28.1,21.9 L 28.2,26.9 L 27.2,27.5 L 27.5,28.2 L 29.3,28.6 L 33.2,27.2 L 33.3,27.9 L 34,28.1 L 32.5,29 L 29.2,30.2 L 26.3,30.7 L 26,29.8 L 26.5,28.1 L 22.3,25.6 L 20.4,22.4 L 2,22.4 L 2,21 L 2,20.9 L 5.8,18 L 4.9,15.3 L 7.3,14.6 L 9.5,14.7 L 10.4,14.8 L 11.3,15.4 L 14.8,14.8 L 16,13.8 L 16.7,13.8 L 16.8,12.2 L 17.1,11.3 L 16.2,10.7 L 16.4,10 L 20.7,6.3 L 22.6,5.3 L 25.4,5.5 Z"), true), // New York
        ["OH"] = new("OH", ParseFrozen(
            "M 32.8,2 L 32.8,14.1 L 31.8,14.6 L 32.3,15.6 L 32.3,16.9 L 31.3,19.1 L 30.7,22.4 L 28,25.3 L 27.1,25.7 L 26.4,25.1 L 25.6,26.4 L 24.8,26.4 L 23.4,30 L 22.4,28.6 L 20.3,33.8 L 18.5,34 L 17.6,32.8 L 16.8,32.5 L 16.5,31 L 15.5,31.3 L 14.7,32.2 L 12.1,31.5 L 11,32.1 L 9.5,30.9 L 7.3,30.5 L 7.2,29.8 L 5.8,27.9 L 3.2,27.9 L 3.3,15.3 L 3.2,4.6 L 12.6,4.2 L 15.3,5.5 L 16.2,6.2 L 16.8,5.5 L 18.4,6.9 L 19.3,7.4 L 22.5,6.2 L 24.4,6.4 L 26.5,4.8 L 29.4,3.1 L 32.8,2 Z"), true), // Ohio
        ["OK"] = new("OK", ParseFrozen(
            "M 12.9,10.4 L 33.3,10.4 L 33.3,12.6 L 34,17.7 L 33.8,25.6 L 31,24.2 L 27.6,24.7 L 26.8,25.4 L 24.7,24.2 L 23.8,25.2 L 21.8,24.1 L 21.2,24.7 L 20,23.5 L 16.2,23 L 16,22.1 L 14.8,22.1 L 14.3,22.2 L 13.5,21.4 L 13.2,21.4 L 13.2,12.6 L 6.4,12.6 L 2,12.6 L 2,10.4 L 5.6,10.4 Z"), true), // Oklahoma
        ["OR"] = new("OR", ParseFrozen(
            "M 7.3,6.6 L 7.7,6.5 L 8.5,7.1 L 8.9,7.8 L 9.1,9.5 L 11.1,10.1 L 12.9,9.2 L 15.3,9.8 L 19.2,9.1 L 24,7.6 L 32.2,7.6 L 32.7,8.6 L 33.7,9 L 34,9.7 L 30.9,16.5 L 32.3,17.8 L 31.8,19.6 L 31.8,29.8 L 3.3,29.8 L 2,25.2 L 3.5,19.8 L 4.2,7.9 L 4.4,6.9 L 6,6.1 L 6.7,6.8 Z"), true), // Oregon
        ["PA"] = new("PA", ParseFrozen(
            "M 6.2,8.8 L 6.2,10.7 L 30.4,10.7 L 32,12.5 L 31.9,13.5 L 34,15.3 L 31.6,18.2 L 32,18.9 L 31.2,20.2 L 32,22.2 L 33.6,23.7 L 33.3,24.3 L 31.6,25.5 L 31.5,26.1 L 30.1,26.7 L 28.9,26.5 L 28,27.3 L 7.7,27.3 L 2,27.3 L 2,20.6 L 2,10.8 Z"), true), // Pennsylvania
        ["PR"] = new("PR", ParseFrozen(
            "M 18,22.9 L 11.7,22.4 L 8.7,24 L 7.5,23.1 L 3.2,23.4 L 4.2,18.6 L 2,15.1 L 5.4,12 L 29.8,13.7 L 33.9,15 L 34,18.4 L 32,18.7 L 29.9,22.2 L 22.2,24 Z"), true), // Puerto Rico
        ["RI"] = new("RI", ParseFrozen(
            "M 28.1,17.6 L 30.7,25.9 L 23.9,26.9 Z M 16.6,2 L 21.7,2 L 23.6,12.8 L 27.1,16.1 L 23,15.4 L 19.4,22.2 L 18.3,31.7 L 5.3,34 L 7.4,29.7 L 7.4,2.5 Z"), true), // Rhode Island
        ["SC"] = new("SC", ParseFrozen(
            "M 5.8,6.4 L 7.3,5.6 L 9.1,5.3 L 17.3,5.7 L 17.3,6.5 L 18,6.1 L 19.1,7.4 L 18.9,8.3 L 26.4,8.5 L 34,16.1 L 32.8,16.5 L 31.4,17.8 L 28.6,22.9 L 27.1,22.9 L 26.7,23.8 L 18.4,30.7 L 16.8,30 L 16.8,28.6 L 15.7,26.5 L 14.8,25.9 L 14.7,24.2 L 14.3,22.9 L 12.5,21.6 L 11.4,20.2 L 11.4,19.2 L 7.2,15.4 L 4.9,11 L 4.2,11.2 L 2,9.4 L 2.1,8.6 L 3.5,6.9 Z"), true), // South Carolina
        ["SD"] = new("SD", ParseFrozen(
            "M 2,8 L 33.5,8 L 33.4,8.7 L 32.2,9.9 L 33,11 L 33.9,11.7 L 33.9,22.2 L 33.4,22.3 L 34,24.4 L 33.2,26.8 L 34,28 L 30.7,26 L 28.7,26 L 28.1,25.8 L 27.6,26.4 L 25.5,25.4 L 25.3,25.1 L 2,25.1 Z"), true), // South Dakota
        ["TN"] = new("TN", ParseFrozen(
            "M 10.4,15 L 10.3,14.1 L 34,14.5 L 33.8,15.6 L 33.1,15.8 L 32.7,16.7 L 32,16.5 L 30.5,17.4 L 30.4,16.9 L 29.9,17.2 L 29.1,18.3 L 26.2,19.2 L 24.3,20.8 L 24.2,21.8 L 2,21.8 L 4.9,16.1 L 4.9,15 Z"), true), // Tennessee
        ["TX"] = new("TX", ParseFrozen(
            "M 13.8,3 L 18.2,3 L 18.2,8.5 L 18.4,8.4 L 18.9,9 L 25.1,10.8 L 25.7,10.2 L 27.1,10.9 L 29.9,10.2 L 32.7,11.3 L 32.7,12.8 L 32.7,15.7 L 34,18.7 L 33.2,22.3 L 32.8,22.3 L 31.6,22.7 L 31.1,22.5 L 31,22 L 29.5,24.6 L 28,25.3 L 26.3,25.1 L 27,25.8 L 26.5,26 L 26.1,25.9 L 24.3,28.9 L 25,32.7 L 24.2,33 L 20.2,31.2 L 19.5,28.5 L 14.8,22.1 L 12.5,21.8 L 10.2,24.3 L 7.2,22.4 L 6.3,19.8 L 2,16 L 2.1,15.7 L 10.7,15.7 L 10.8,3 L 10.9,3 Z"), true), // Texas
        ["UT"] = new("UT", ParseFrozen(
            "M 15,2 L 20.5,2 L 20.5,8.4 L 30.3,8.4 L 30.3,34 L 23.1,34 L 5.7,34 L 5.7,2 Z"), true), // Utah
        ["VA"] = new("VA", ParseFrozen(
            "M 33.4,17.9 L 34,17.9 L 31.2,22.2 L 31,21.6 L 31.4,20.1 L 32.4,18.2 Z M 22.2,11 L 24.2,12.6 L 24.6,11.7 L 25.2,11.7 L 25.6,12.1 L 25.6,12.8 L 26.4,13.1 L 26.9,13.5 L 27.2,14.2 L 26.3,16.4 L 27.3,16.2 L 27.5,17 L 30.2,18.6 L 29.6,22.1 L 30.1,22.4 L 29.6,23 L 28.8,22.2 L 28.6,22.5 L 29.3,23.1 L 31.2,23.2 L 31.6,25 L 2,24.7 L 4,24.1 L 8.5,20.2 L 9.6,21.8 L 14.8,20.4 L 17.3,15.2 L 17.9,15.8 L 18.6,16 L 18.9,15.6 L 19.8,13.9 L 20.2,14.3 L 22,12.4 Z"), true), // Virginia
        ["VT"] = new("VT", ParseFrozen(
            "M 27.7,2 L 27.8,3.4 L 26.4,5.7 L 27.4,8 L 25.7,10.4 L 22.3,11.7 L 22.4,15.1 L 18.9,22.2 L 18.1,28.1 L 18.2,30.1 L 17.3,30.9 L 17.2,32.9 L 18.1,34 L 9.9,33.8 L 9.8,32.5 L 10.1,22.9 L 8.5,20.6 L 9.1,19.4 L 8.2,15.6 L 9.4,12.7 L 9.6,10.1 L 8.7,7.5 L 9.2,4.9 L 9.1,2 L 19.6,2.2 Z"), true), // Vermont
        ["WA"] = new("WA", ParseFrozen(
            "M 33.5,7.5 L 33.4,23.6 L 34,24.7 L 34,25.8 L 25.5,25.7 L 20.5,27.4 L 19.3,27.6 L 18.7,27.3 L 16.5,28.1 L 13.9,27.5 L 12.1,28.5 L 10,27.8 L 9.8,26 L 9.4,25.2 L 8.5,24.6 L 8.1,24.7 L 7.5,24.8 L 4.6,23.7 L 4.8,22.9 L 5.3,22.5 L 4.5,21.2 L 3.1,15.2 L 2.3,14.3 L 2,12.5 L 2.5,11.3 L 3.3,11.9 L 5,12.6 L 9.8,13.1 L 10.5,14.4 L 11,14.3 L 11.1,16.1 L 11.4,17.7 L 12.2,13.4 L 11.1,9 L 10.5,8.9 L 9.9,8.2 L 10,7.5 Z"), true), // Washington
        ["WI"] = new("WI", ParseFrozen(
            "M 15.7,4.8 L 16.6,5.2 L 17.2,6.4 L 27.4,9.4 L 28,10.3 L 29.1,11.2 L 29,12.4 L 28.5,13.4 L 29.7,13.6 L 29.3,14.6 L 30,15.3 L 27.7,19.2 L 32.9,14.4 L 29.3,24.1 L 28.4,28.6 L 28.9,34 L 23.9,34 L 14.5,33.9 L 14.2,33 L 12.4,32.2 L 12.4,28.5 L 10.5,23.2 L 3.5,17.8 L 4.4,12.9 L 3.2,10.9 L 6.1,8.3 L 6.1,4.1 L 13.5,2 L 14,2.5 L 13.3,3.5 L 15,4.7 Z"), true), // Wisconsin
        ["WV"] = new("WV", ParseFrozen(
            "M 15.7,3.6 L 15.7,11.3 L 22.5,11.3 L 22.5,15.6 L 23.7,14.8 L 25,13.4 L 25.9,13.7 L 27.2,12.4 L 29.1,13 L 31,11.5 L 32.1,12.3 L 33.2,12.3 L 34,14.6 L 33.3,16.2 L 29.9,13.4 L 29.5,15.9 L 26.5,19.3 L 25.7,18.6 L 24.3,21.6 L 23.6,22.2 L 22.5,21.9 L 21.4,20.7 L 17.2,29.8 L 8.1,32.4 L 2.8,26.3 L 2,24.7 L 2.2,22.2 L 3.9,22 L 5.8,17.1 L 6.8,18.4 L 8.1,15 L 11.2,14.1 L 13.7,11.4 L 14.3,8.3 L 15.2,6.3 L 15.2,5 L 14.8,4.1 Z"), true), // West Virginia
        ["WY"] = new("WY", ParseFrozen(
            "M 11,5.5 L 25.5,5.5 L 34,5.5 L 34,18 L 34,30.5 L 2,30.5 L 2,5.5 Z"), true), // Wyoming
    };

    private static readonly Dictionary<string, UsStateIconInfo> ByMapId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["texas-high-plains"] = ByPostalCode["TX"],
        ["nebraska-great-plains"] = ByPostalCode["NE"],
        ["nevada-mojave-desert"] = ByPostalCode["NV"],
        ["colorado-front-range"] = ByPostalCode["CO"],
        ["michigan-upper-peninsula"] = ByPostalCode["MI"],
        ["utah-redrock-canyon"] = ByPostalCode["UT"],
        ["california-coastal-basin"] = ByPostalCode["CA"],
        ["virginia-atlantic-offshore"] = ByPostalCode["VA"],
    };

    private static readonly Dictionary<string, UsStateIconInfo> ByStateName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Alaska"] = ByPostalCode["AK"],
        ["Alabama"] = ByPostalCode["AL"],
        ["Arkansas"] = ByPostalCode["AR"],
        ["Arizona"] = ByPostalCode["AZ"],
        ["California"] = ByPostalCode["CA"],
        ["Colorado"] = ByPostalCode["CO"],
        ["Connecticut"] = ByPostalCode["CT"],
        ["Delaware"] = ByPostalCode["DE"],
        ["Florida"] = ByPostalCode["FL"],
        ["Georgia"] = ByPostalCode["GA"],
        ["Hawaii"] = ByPostalCode["HI"],
        ["Iowa"] = ByPostalCode["IA"],
        ["Idaho"] = ByPostalCode["ID"],
        ["Illinois"] = ByPostalCode["IL"],
        ["Indiana"] = ByPostalCode["IN"],
        ["Kansas"] = ByPostalCode["KS"],
        ["Kentucky"] = ByPostalCode["KY"],
        ["Louisiana"] = ByPostalCode["LA"],
        ["Massachusetts"] = ByPostalCode["MA"],
        ["Maryland"] = ByPostalCode["MD"],
        ["Maine"] = ByPostalCode["ME"],
        ["Michigan"] = ByPostalCode["MI"],
        ["Minnesota"] = ByPostalCode["MN"],
        ["Missouri"] = ByPostalCode["MO"],
        ["Mississippi"] = ByPostalCode["MS"],
        ["Montana"] = ByPostalCode["MT"],
        ["North Carolina"] = ByPostalCode["NC"],
        ["North Dakota"] = ByPostalCode["ND"],
        ["Nebraska"] = ByPostalCode["NE"],
        ["New Hampshire"] = ByPostalCode["NH"],
        ["New Jersey"] = ByPostalCode["NJ"],
        ["New Mexico"] = ByPostalCode["NM"],
        ["Nevada"] = ByPostalCode["NV"],
        ["New York"] = ByPostalCode["NY"],
        ["Ohio"] = ByPostalCode["OH"],
        ["Oklahoma"] = ByPostalCode["OK"],
        ["Oregon"] = ByPostalCode["OR"],
        ["Pennsylvania"] = ByPostalCode["PA"],
        ["Puerto Rico"] = ByPostalCode["PR"],
        ["Rhode Island"] = ByPostalCode["RI"],
        ["South Carolina"] = ByPostalCode["SC"],
        ["South Dakota"] = ByPostalCode["SD"],
        ["Tennessee"] = ByPostalCode["TN"],
        ["Texas"] = ByPostalCode["TX"],
        ["Utah"] = ByPostalCode["UT"],
        ["Virginia"] = ByPostalCode["VA"],
        ["Vermont"] = ByPostalCode["VT"],
        ["Washington"] = ByPostalCode["WA"],
        ["Wisconsin"] = ByPostalCode["WI"],
        ["West Virginia"] = ByPostalCode["WV"],
        ["Wyoming"] = ByPostalCode["WY"],
    };

    public static IReadOnlyDictionary<string, UsStateIconInfo> AllStatesByCode => ByPostalCode;

    public static IReadOnlyCollection<string> KnownMapIds => ByMapId.Keys;

    public static UsStateIconInfo Resolve(string? mapId, string? usState = null)
    {
        if (!string.IsNullOrWhiteSpace(mapId) && ByMapId.TryGetValue(mapId.Trim(), out var byId))
        {
            return byId;
        }
        if (!string.IsNullOrWhiteSpace(usState))
        {
            string key = usState.Trim();
            if (ByPostalCode.TryGetValue(key, out var byCode))
            {
                return byCode;
            }
            if (ByStateName.TryGetValue(key, out var byState))
            {
                return byState;
            }
        }
        return FallbackIcon;
    }

    private static Geometry ParseFrozen(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }
}
