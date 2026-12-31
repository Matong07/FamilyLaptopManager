namespace FamilyLaptopManager.Shared.Enums;

/// <summary>
/// Vai trò của thiết bị trong hệ thống Family Laptop Manager.
/// </summary>
public enum DeviceRole
{
    Unknown = 0,
    Admin = 1,
    Client = 2
}

/// <summary>
/// Trạng thái thiết bị hiển thị trên Dashboard Admin (mục 3.1).
/// </summary>
public enum DeviceStatus
{
    Offline = 0,
    Connecting = 1,
    Online = 2,
    Disconnected = 3,
    UpdateRequired = 4
}

/// <summary>
/// Trạng thái kết nối mạng tầng giao vận của NetworkService.
/// </summary>
public enum ConnectionState
{
    Disconnected = 0,
    Connecting = 1,
    Connected = 2,
    Reconnecting = 3,
    Faulted = 4
}

/// <summary>
/// Chế độ kết nối mạng; thiết kế trừu tượng để sau này chuyển từ Radmin VPN
/// sang WireGuard hoặc Server trung gian mà không viết lại ứng dụng.
/// </summary>
public enum NetworkTransportMode
{
    RadminVpnDirect = 0,
    WireGuardDirect = 1,
    RelayServer = 2
}

/// <summary>
/// Loại chính sách quản trị áp dụng trên Client.
/// </summary>
public enum PolicyType
{
    ScreenTime = 0,
    ApplicationControl = 1
}

/// <summary>
/// Phân loại ứng dụng trong chính sách kiểm soát.
/// </summary>
public enum AppCategory
{
    Uncategorized = 0,
    Study = 1,
    Allowed = 2,
    EntertainmentRestricted = 3,
    System = 4
}

/// <summary>
/// Loại sự kiện trong nhật ký quản trị (mục 7).
/// </summary>
public enum AuditEventType
{
    SystemStartup = 0,
    SystemShutdown = 1,
    AdminLogin = 2,
    DevicePaired = 3,
    DeviceUnpaired = 4,
    TokenRevoked = 5,
    DeviceConnected = 6,
    DeviceDisconnected = 7,
    PolicyUpdated = 8,
    PolicyApplied = 9,
    NotificationSent = 10,
    SupportRequested = 11,
    SupportSessionStarted = 12,
    SupportSessionEnded = 13,
    RemoteActionRequested = 14,
    SecurityScanRequested = 15,
    AuthorizationDenied = 16,
    NetworkCheckExecuted = 17,
    SettingsUpdated = 18
}

/// <summary>
/// Kết quả thực hiện thao tác quản trị.
/// </summary>
public enum AuditStatus
{
    Success = 0,
    Failed = 1,
    Denied = 2,
    PendingConsent = 3,
    CancelledByUser = 4
}

/// <summary>
/// Trạng thái yêu cầu hỗ trợ kỹ thuật từ Client.
/// </summary>
public enum SupportRequestStatus
{
    Open = 0,
    Acknowledged = 1,
    InProgress = 2,
    Resolved = 3,
    Cancelled = 4
}

/// <summary>
/// Trạng thái phiên chia sẻ màn hình/hỗ trợ từ xa có chấp thuận của Client.
/// </summary>
public enum SupportSessionState
{
    None = 0,
    WaitingClientConsent = 1,
    Active = 2,
    RejectedByClient = 3,
    EndedByClient = 4,
    EndedByAdmin = 5,
    Disconnected = 6
}

/// <summary>
/// Các thao tác quản trị từ xa yêu cầu xác thực và/hoặc xác nhận từ Client.
/// </summary>
public enum RemoteActionType
{
    LockScreen = 0,
    Restart = 1,
    Shutdown = 2,
    DefenderQuickScan = 3,
    CheckWindowsUpdate = 4,
    PauseScreenTimePolicy = 5,
    ExtendScreenTime = 6
}

/// <summary>
/// Loại sự kiện chuột / bàn phím cho phiên điều khiển hỗ trợ từ xa (CHỈ chạy khi Client chấp thuận và SessionState == Active).
/// </summary>
public enum RemoteInputEventType
{
    MouseMove = 0,
    LeftDown = 1,
    LeftUp = 2,
    LeftDoubleClick = 3,
    RightDown = 4,
    RightUp = 5,
    MiddleDown = 6,
    MiddleUp = 7,
    MouseWheel = 8,
    KeyDown = 9,
    KeyUp = 10
}
