public class User
{
    public int id { get; set; }
    public string name { get; set; } = string.Empty;
    public string email { get; set; } = string.Empty;
    public string password_hash { get; set; } = string.Empty;
    public Status status { get; set; } = Status.Unverified;
    public Status? status_before_block { get; set; }
    public string? verification_token { get; set; }
    public DateTime created_at { get; set; }
    public DateTime last_active_at { get; set; }
}