namespace Tuesday.Web;

public static partial class AcademyCatalog
{
    private static readonly Dictionary<string, (int Seconds, (double Start, string Name)[] Chapters)> Videos = new()
    {
        ["practical1"] = (154, [
            (4.200, "Find your workspace"),
            (23.567, "Give the work an owner"),
            (41.733, "See what is waiting"),
            (57.900, "Plan the handover"),
            (74.967, "Save the customer"),
            (93.133, "Record the conversation"),
            (110.900, "Create the opportunity"),
            (130.667, "Set a reminder"),
        ]),
        ["practical2"] = (167, [
            (4.200, "Start with evidence"),
            (24.467, "Attach the source"),
            (42.900, "Keep facts current"),
            (63.967, "Prepare the launch"),
            (85.500, "Brief the expert"),
            (104.967, "Create an image"),
            (125.467, "Review with a partner"),
            (143.333, "Choose the date"),
        ]),
        ["practical3"] = (171, [
            (4.200, "Choose a service"),
            (21.433, "Connect a model"),
            (41.533, "Choose a specialist"),
            (58.100, "Limit the assignment"),
            (78.267, "Connect your main agent"),
            (99.967, "Separate permissions"),
            (125.333, "Check partner access"),
            (145.600, "Check a failed delivery"),
        ]),
        ["practical4"] = (168, [
            (4.200, "Check your access"),
            (22.367, "Enable three services"),
            (46.400, "Set consent permissions"),
            (64.833, "Register the callback"),
            (87.267, "Save the registration"),
            (106.733, "Choose your account"),
            (124.900, "Select the campaign"),
            (143.167, "Save each feed"),
        ]),
        ["practical5"] = (166, [
            (4.200, "Compare equal periods"),
            (22.067, "Find a conversion loss"),
            (42.633, "Choose one experiment"),
            (60.400, "Look for search demand"),
            (79.700, "Track a competing brand"),
            (100.767, "Protect recurring revenue"),
            (121.033, "Read the forecast"),
            (142.267, "Measure your target"),
        ]),
        ["practical6"] = (177, [
            (4.200, "Set the boundaries"),
            (27.967, "Share only what you choose"),
            (46.700, "Run one review"),
            (64.867, "Import the review"),
            (83.533, "Handle one task yourself"),
            (103.000, "Preview manager choices"),
            (124.133, "Delegate future tasks"),
            (145.500, "Build a daily habit"),
        ]),
    };

    public static int Length(string id) => id == "welcome" ? 385 : Videos.GetValueOrDefault(id).Seconds;
    public static (double Start, string Name)[] Parts(string id) => id == "welcome" ? Chapters : Videos[id].Chapters;
}
