namespace Events.Api.Models;

// A Seattle neighborhood admins manage in the admin portal (Locations → Neighborhoods). Locations refer to one by name.
public class Neighborhood
{
    public int Id { get; set; }

    // As the admin wrote it, e.g. "Capitol Hill". Unique, ignoring upper/lower case.
    public required string Name { get; set; }
}
