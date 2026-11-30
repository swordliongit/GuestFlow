using GuestFlow.Domain.Requests;

namespace GuestFlow.Web;

public static class Labels
{
    public static string Of(Department d) => d switch
    {
        Department.FrontOffice => "Ön büro",
        Department.Housekeeping => "Kat hizmetleri",
        Department.Technical => "Teknik servis",
        Department.FoodAndBeverage => "Yiyecek-içecek",
        Department.GuestRelations => "Misafir ilişkileri",
        _ => d.ToString(),
    };

    public static string Of(Priority p) => p switch
    {
        Priority.Urgent => "ACİL",
        Priority.High => "Yüksek",
        Priority.Normal => "Normal",
        Priority.Low => "Düşük",
        _ => p.ToString(),
    };
}
