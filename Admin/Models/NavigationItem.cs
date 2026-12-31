namespace FamilyLaptopManager.Admin.Models;

/// <summary>
/// Mục điều hướng trên thanh bên của ứng dụng Admin.
/// </summary>
public sealed record NavigationItem(
    string Key,
    string Title,
    string PhaseLabel,
    string Description);
