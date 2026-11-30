namespace GuestFlow.Domain.Requests;

public enum RequestStatus
{
    Received = 0,
    Triaged = 1,
    Claimed = 2,
    Resolved = 3,
}

public enum Department
{
    FrontOffice = 0,
    Housekeeping = 1,
    Technical = 2,
    FoodAndBeverage = 3,
    GuestRelations = 4,
}

public enum Priority
{
    Low = 0,
    Normal = 1,
    High = 2,
    Urgent = 3,
}
