using Moq;
using StoryPlatform.Application.Abstractions.Payments;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.Payments.DTOs;
using StoryPlatform.Application.Features.Payments.Interfaces;
using StoryPlatform.Application.Features.Payments.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Payments;

public class PaymentServiceTests
{
    private const int ParentId = 1;
    private const int OtherParentId = 2;
    private const int AdminId = 9;
    private const int LegacyPlanId = 1;
    private const int ReadingPlanId = 2;
    private const int CreativePlanId = 3;
    private const int AddOnPlanId = 4;
    private const int CreatorPackPlanId = 5;
    private const int FamilyPlanId = 21;
    private const int CreatorMonthlyPlanId = 22;
    private const int SubmitPlanId = 23;
    private const int CreatorAddOnPlanId = 24;
    private const int CreatorId = 7;
    private const string AddOnLockedReason = "Hãy đăng ký Gói Đọc hoặc Gói Sáng tạo trước khi mua Gói bổ sung.";

    private readonly InMemoryUnitOfWork _store = new();
    private readonly Mock<IAuditLogWriter> _auditLogWriter = new();
    private readonly Mock<INotificationService> _notificationService = new();
    private readonly Mock<ISePayQrUrlBuilder> _qrUrlBuilder = new();
    private readonly Mock<ISePayWebhookAuthenticator> _webhookAuthenticator = new();
    private readonly Mock<ISubscriptionService> _subscriptionService = new();
    private readonly PaymentService _sut;
    private int _nextTransactionId = 1;

    public PaymentServiceTests()
    {
        _store.Seed(new UserAccount { Id = ParentId, Role = UserRole.User, Status = AccountStatus.Active, Email = "p1@x.com", Username = "parent_one", FullName = "Phụ huynh Một" });
        _store.Seed(new UserAccount { Id = AdminId, Role = UserRole.Administrator, Status = AccountStatus.Active, Username = "admin_demo" });
        _store.Seed(new UserAccount { Id = OtherParentId, Role = UserRole.User, Status = AccountStatus.Active, Email = "p2@x.com", Username = "parent_two", FullName = "Phụ huynh Hai" });
        _store.Seed(new UserAccount { Id = AdminId, Role = UserRole.Administrator, Email = "admin@x.com", Username = "admin", FullName = "Quản trị" });
        _store.Seed(new UserAccount { Id = CreatorId, Role = UserRole.ContentCreator, Status = AccountStatus.Active, Email = "c@x.com", Username = "creator", FullName = "Tác giả" });
        _store.Seed(new SubscriptionPlan { Id = LegacyPlanId, Name = "Personal", PlanType = PlanType.Legacy, PriceVnd = 49000, AiCredits = 50, IsActive = false });
        _store.Seed(new SubscriptionPlan { Id = ReadingPlanId, Name = "Gói Đọc", PlanType = PlanType.Reading, PriceVnd = 49000, AiCredits = 0 });
        _store.Seed(new SubscriptionPlan { Id = CreativePlanId, Name = "Gói Sáng tạo", PlanType = PlanType.Creative, PriceVnd = 99000, AiCredits = 4 });
        _store.Seed(new SubscriptionPlan { Id = AddOnPlanId, Name = "Add-on", PlanType = PlanType.AddOn, PriceVnd = 29000, AiCredits = 2 });
        _store.Seed(new SubscriptionPlan { Id = CreatorPackPlanId, Name = "Gói nhà sáng tạo", PlanType = PlanType.CreatorPack, Audience = PlanAudience.Creator, PriceVnd = 99000, AiCredits = 6, SubmitCredits = 20 });

        _notificationService
            .Setup(service => service.CreateAsync(
                It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NotificationDto());
        _qrUrlBuilder.Setup(builder => builder.BuildQrCodeUrl(It.IsAny<int>(), It.IsAny<string>()))
            .Returns("https://qr.sepay.vn/img?fake=1");
        _webhookAuthenticator.Setup(auth => auth.IsValid(It.IsAny<string?>())).Returns(true);

        _sut = new PaymentService(
            _store, _auditLogWriter.Object, _notificationService.Object,
            _qrUrlBuilder.Object, _webhookAuthenticator.Object, _subscriptionService.Object);
    }

    /// <summary>Gói tháng và gói mua thêm mở bán từ 2026-12-25.</summary>
    private void SeedMonthlyLineup()
    {
        _store.Seed(new SubscriptionPlan { Id = FamilyPlanId, Name = "Gói Đọc Gia đình", PlanType = PlanType.Reading, PriceVnd = 89000 });
        _store.Seed(new SubscriptionPlan { Id = CreatorMonthlyPlanId, Name = "Gói Creator", PlanType = PlanType.CreatorMonthly, Audience = PlanAudience.Creator, PriceVnd = 129000, AiCredits = 3, SubmitCredits = 10 });
        _store.Seed(new SubscriptionPlan { Id = SubmitPlanId, Name = "Gói Gửi duyệt", PlanType = PlanType.CreatorMonthly, Audience = PlanAudience.Creator, PriceVnd = 49000, SubmitCredits = 20 });
        _store.Seed(new SubscriptionPlan { Id = CreatorAddOnPlanId, Name = "Thêm lượt gửi duyệt", PlanType = PlanType.AddOn, Audience = PlanAudience.Creator, PriceVnd = 19000, SubmitCredits = 5 });
    }

    private SubscriptionPlan Plan(int id) => _store.Items<SubscriptionPlan>().Single(plan => plan.Id == id);

    private void HasActivePlan(int userId = ParentId, int planId = ReadingPlanId) =>
        _subscriptionService
            .Setup(service => service.GetActiveAsync(userId, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserSubscription
            {
                UserId = userId, PlanId = planId, Status = SubscriptionStatus.Active,
                StartAt = DateTime.UtcNow.AddDays(-5), EndAt = DateTime.UtcNow.AddDays(25)
            });

    private PaymentTransaction SeedTransaction(
        int planId, PaymentStatus status = PaymentStatus.Pending, int payerUserId = ParentId,
        DateTime? expiresAt = null, DateTime? createdAt = null, string? code = null)
    {
        var id = _nextTransactionId++;
        return _store.Seed(new PaymentTransaction
        {
            Id = id,
            PlanId = planId,
            PayerUserId = payerUserId,
            PayerUser = _store.Items<UserAccount>().Single(user => user.Id == payerUserId),
            TransactionCode = code ?? $"SEPAYTEST{id:D6}",
            Amount = Plan(planId).PriceVnd,
            Status = status,
            QrCodeUrl = "https://qr.sepay.vn/img?seed=1",
            ExpiresAt = expiresAt ?? DateTime.UtcNow.AddMinutes(10),
            CreatedAt = createdAt ?? DateTime.UtcNow
        });
    }

    private void VerifyPlanApplied(PaymentTransaction transaction, Times times) =>
        _subscriptionService.Verify(
            service => service.ApplyPaidTransactionAsync(
                transaction, It.Is<SubscriptionPlan>(plan => plan.Id == transaction.PlanId),
                It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            times);

    private void VerifyNoPlanApplied() =>
        _subscriptionService.Verify(
            service => service.ApplyPaidTransactionAsync(
                It.IsAny<PaymentTransaction>(), It.IsAny<SubscriptionPlan>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Never);

    private void VerifyAudit(string action, Times times) =>
        _auditLogWriter.Verify(
            writer => writer.LogAsync(
                It.IsAny<int?>(), action, nameof(PaymentTransaction), It.IsAny<int>(),
                It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()),
            times);

    // ---------- ListActivePlansAsync ----------

    [Fact]
    public async Task ListActivePlansAsync_ExcludesLegacyAndInactive()
    {
        _store.Seed(new SubscriptionPlan { Id = 5, Name = "Gói thử", PlanType = PlanType.Creative, PriceVnd = 1, AiCredits = 1, IsActive = false });
        _store.Seed(new SubscriptionPlan { Id = 6, Name = "Personal 2", PlanType = PlanType.Legacy, PriceVnd = 1, AiCredits = 1, IsActive = true });

        var result = await _sut.ListActivePlansAsync(ParentId);

        Assert.Equal(
            [(ReadingPlanId, "Reading", 49000, 0), (CreativePlanId, "Creative", 99000, 4), (AddOnPlanId, "AddOn", 29000, 2)],
            result.Select(plan => (plan.Id, plan.PlanType, plan.PriceVnd, plan.AiCredits)));
    }

    [Fact]
    public async Task ListActivePlansAsync_FreeAccount_AddOnIsLocked()
    {
        var result = await _sut.ListActivePlansAsync(ParentId);

        var addOn = result.Single(plan => plan.PlanType == "AddOn");
        Assert.Equal((false, AddOnLockedReason), (addOn.IsPurchasable, addOn.LockedReason));
        Assert.All(
            result.Where(plan => plan.PlanType != "AddOn"),
            plan => Assert.Equal((true, (string?)null), (plan.IsPurchasable, plan.LockedReason)));
    }

    [Fact]
    public async Task ListActivePlansAsync_WithActivePlan_AddOnIsPurchasable()
    {
        HasActivePlan();

        var result = await _sut.ListActivePlansAsync(ParentId);

        var addOn = result.Single(plan => plan.PlanType == "AddOn");
        Assert.Equal((true, (string?)null), (addOn.IsPurchasable, addOn.LockedReason));
    }

    // ---------- CreateTransactionAsync ----------

    [Theory]
    [InlineData(ReadingPlanId)]
    [InlineData(CreativePlanId)]
    public async Task CreatePayment_ReadingAndCreative_RuleOpens(int planId)
    {
        await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = planId });

        Assert.Equal(LibraryLimitRule.Opens, Assert.Single(_store.Items<PaymentTransaction>()).LibraryLimitRule);
    }

    [Theory]
    [InlineData(AddOnPlanId, ParentId)]
    [InlineData(CreatorMonthlyPlanId, CreatorId)]
    public async Task CreatePayment_AddOnAndCreatorMonthly_RuleNewStories(int planId, int payerId)
    {
        SeedMonthlyLineup();
        HasActivePlan();

        await _sut.CreateTransactionAsync(payerId, new CreatePaymentTransactionRequestDto { PlanId = planId });

        Assert.Equal(LibraryLimitRule.NewStories, Assert.Single(_store.Items<PaymentTransaction>()).LibraryLimitRule);
    }

    [Fact]
    public void PaymentTransaction_DefaultRule_IsNewStories()
    {
        Assert.Equal(LibraryLimitRule.NewStories, new PaymentTransaction().LibraryLimitRule);
    }

    [Fact]
    public void PlanSettings_DefaultFreeLibraryLimit_Is7()
    {
        Assert.Equal(7, new PlanSettings().FreeWeeklyNewLibraryStories);
    }

    [Fact]
    public async Task CreatePayment_ReadingPlan_SnapshotsNewLibraryStoriesLimit()
    {
        Plan(ReadingPlanId).WeeklyNewLibraryStories = 24;

        await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = ReadingPlanId });

        Assert.Equal(24, Assert.Single(_store.Items<PaymentTransaction>()).NewLibraryStoriesLimit);
    }

    [Fact]
    public async Task CreatePayment_CreativePlanUnlimited_SnapshotsNull()
    {
        await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = CreativePlanId });

        Assert.Null(Assert.Single(_store.Items<PaymentTransaction>()).NewLibraryStoriesLimit);
    }

    [Theory]
    [InlineData(AddOnPlanId, ParentId)]
    [InlineData(CreatorMonthlyPlanId, CreatorId)]
    public async Task CreatePayment_AddOnAndCreatorMonthly_SnapshotNull(int planId, int payerId)
    {
        SeedMonthlyLineup();
        Plan(planId).WeeklyNewLibraryStories = 5;
        HasActivePlan();

        await _sut.CreateTransactionAsync(payerId, new CreatePaymentTransactionRequestDto { PlanId = planId });

        Assert.Null(Assert.Single(_store.Items<PaymentTransaction>()).NewLibraryStoriesLimit);
    }

    [Fact]
    public async Task CreateTransactionAsync_PlanNotFound_ThrowsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(
            () => _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = 999 }));
    }

    [Fact]
    public async Task CreateTransactionAsync_PlanInactive_ThrowsBadRequest()
    {
        Plan(CreativePlanId).IsActive = false;

        await Assert.ThrowsAsync<BadRequestException>(
            () => _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = CreativePlanId }));
    }

    [Fact]
    public async Task CreateTransactionAsync_LegacyPlan_ThrowsBadRequest()
    {
        Plan(LegacyPlanId).IsActive = true;

        await Assert.ThrowsAsync<BadRequestException>(
            () => _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = LegacyPlanId }));

        Assert.Empty(_store.Items<PaymentTransaction>());
    }

    [Theory]
    [InlineData(UserRole.Administrator)]
    [InlineData(UserRole.Moderator)]
    public async Task CreateTransactionAsync_NonParentPayer_ThrowsForbidden(UserRole role)
    {
        _store.Seed(new UserAccount { Id = 50, Role = role, Email = "staff@x.com" });

        await Assert.ThrowsAsync<ForbiddenException>(
            () => _sut.CreateTransactionAsync(50, new CreatePaymentTransactionRequestDto { PlanId = ReadingPlanId }));
    }

    [Fact]
    public async Task CreateTransactionAsync_ValidCreative_CreatesPendingTransactionWithQr()
    {
        var before = DateTime.UtcNow;

        var result = await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = CreativePlanId });

        var stored = Assert.Single(_store.Items<PaymentTransaction>());
        Assert.Equal((ParentId, CreativePlanId, 99000, PaymentStatus.Pending), (stored.PayerUserId, stored.PlanId, stored.Amount, stored.Status));
        Assert.StartsWith("SEPAY", stored.TransactionCode);
        Assert.Equal(15, stored.TransactionCode.Length);
        Assert.InRange(stored.ExpiresAt, before.AddMinutes(15), DateTime.UtcNow.AddMinutes(15));
        Assert.Equal(
            ("Gói Sáng tạo", "Creative", "Pending", "https://qr.sepay.vn/img?fake=1"),
            (result.PlanName, result.PlanType, result.Status, result.QrCodeUrl));
        _qrUrlBuilder.Verify(builder => builder.BuildQrCodeUrl(99000, stored.TransactionCode), Times.Once);
    }

    [Fact]
    public async Task CreateTransactionAsync_SnapshotsPlanCredits()
    {
        await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = CreativePlanId });

        Assert.Equal(4, Assert.Single(_store.Items<PaymentTransaction>()).AiCredits);
    }

    [Fact]
    public async Task CreateTransactionAsync_PendingCreativeExists_BuyingReading_ThrowsConflict()
    {
        SeedTransaction(CreativePlanId);

        await Assert.ThrowsAsync<ConflictException>(
            () => _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = ReadingPlanId }));

        Assert.Single(_store.Items<PaymentTransaction>());
    }

    [Fact]
    public async Task CreateTransactionAsync_PendingAddOnExists_BuyingReading_Succeeds()
    {
        SeedTransaction(AddOnPlanId);

        var result = await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = ReadingPlanId });

        Assert.Equal("Reading", result.PlanType);
    }

    [Fact]
    public async Task CreateTransactionAsync_AnotherParentsPendingPlan_DoesNotBlock()
    {
        SeedTransaction(CreativePlanId, payerUserId: OtherParentId);

        var result = await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = CreativePlanId });

        Assert.Equal("Pending", result.Status);
    }

    [Fact]
    public async Task CreateTransactionAsync_StalePendingPastExpiry_DoesNotBlock()
    {
        SeedTransaction(ReadingPlanId, expiresAt: DateTime.UtcNow.AddMinutes(-1));

        var result = await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = ReadingPlanId });

        Assert.Equal("Pending", result.Status);
        Assert.Equal(2, _store.Items<PaymentTransaction>().Count);
    }

    [Fact]
    public async Task CreateTransactionAsync_AddOn_NoActivePlan_ThrowsConflict()
    {
        var error = await Assert.ThrowsAsync<ConflictException>(
            () => _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = AddOnPlanId }));

        Assert.Equal(AddOnLockedReason, error.Message);
        Assert.Empty(_store.Items<PaymentTransaction>());
    }

    [Fact]
    public async Task CreateTransactionAsync_AddOn_PendingAddOnExists_ThrowsConflict()
    {
        HasActivePlan();
        SeedTransaction(AddOnPlanId);

        var exception = await Assert.ThrowsAsync<ConflictException>(
            () => _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = AddOnPlanId }));
        Assert.Contains("giao dịch Gói bổ sung chờ thanh toán", exception.Message);
    }

    [Fact]
    public async Task CreateTransactionAsync_AddOn_WithActivePlanAndPendingPlanPurchase_CreatesPending29000()
    {
        HasActivePlan();
        SeedTransaction(CreativePlanId);

        var result = await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = AddOnPlanId });

        Assert.Equal((29000, "Pending", "AddOn"), (result.Amount, result.Status, result.PlanType));
    }

    // ---------- Đối tượng của gói: phụ huynh / Creator (2f) ----------

    [Fact]
    public async Task ListActivePlansAsync_Parent_DoesNotSeeTheCreatorPack()
    {
        var result = await _sut.ListActivePlansAsync(ParentId);

        Assert.Equal(["Reading", "Creative", "AddOn"], result.Select(plan => plan.PlanType));
        Assert.All(result, plan => Assert.Equal("User", plan.Audience));
    }

    [Fact]
    public async Task ListActivePlansAsync_Creator_SeesOnlyCreatorPlans_HidesThePackEvenWhenActive()
    {
        SeedMonthlyLineup();

        var result = await _sut.ListActivePlansAsync(CreatorId);

        Assert.True(Plan(CreatorPackPlanId).IsActive);
        Assert.Equal(
            [(SubmitPlanId, "CreatorMonthly", 49000, 0, 20), (CreatorMonthlyPlanId, "CreatorMonthly", 129000, 3, 10), (CreatorAddOnPlanId, "AddOn", 19000, 0, 5)],
            result.Select(plan => (plan.Id, plan.PlanType, plan.PriceVnd, plan.AiCredits, plan.SubmitCredits)));
        Assert.All(result, plan => Assert.Equal("Creator", plan.Audience));
    }

    [Theory]
    [InlineData(UserRole.Administrator)]
    [InlineData(UserRole.Moderator)]
    public async Task ListActivePlansAsync_StaffSeeNoPlansForSale(UserRole role)
    {
        _store.Seed(new UserAccount { Id = 60, Role = role, Status = AccountStatus.Active, Email = "s@x.com" });

        Assert.Empty(await _sut.ListActivePlansAsync(60));
    }

    [Fact]
    public async Task CreateTransactionAsync_Creator_BuysTheMonthlyPlan_WithCreditsSnapshotted()
    {
        SeedMonthlyLineup();

        var result = await _sut.CreateTransactionAsync(CreatorId, new CreatePaymentTransactionRequestDto { PlanId = CreatorMonthlyPlanId });

        var stored = Assert.Single(_store.Items<PaymentTransaction>());
        Assert.Equal((CreatorId, 129000, (int?)3, (int?)10, PaymentStatus.Pending),
            (stored.PayerUserId, stored.Amount, stored.AiCredits, stored.SubmitCredits, stored.Status));
        Assert.Equal(("Gói Creator", "CreatorMonthly"), (result.PlanName, result.PlanType));
    }

    [Fact]
    public async Task CreateTransactionAsync_ParentBuyingACreatorPlan_ThrowsForbidden()
    {
        SeedMonthlyLineup();

        await Assert.ThrowsAsync<ForbiddenException>(
            () => _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = CreatorMonthlyPlanId }));

        Assert.Empty(_store.Items<PaymentTransaction>());
    }

    [Theory]
    [InlineData(ReadingPlanId)]
    [InlineData(CreativePlanId)]
    [InlineData(AddOnPlanId)]
    public async Task CreateTransactionAsync_CreatorBuyingAParentPlan_ThrowsForbidden(int planId)
    {
        HasActivePlan(CreatorId);

        await Assert.ThrowsAsync<ForbiddenException>(
            () => _sut.CreateTransactionAsync(CreatorId, new CreatePaymentTransactionRequestDto { PlanId = planId }));
    }

    [Theory]
    [InlineData(UserRole.ContentCreator, AccountStatus.Registered, CreatorMonthlyPlanId)]
    [InlineData(UserRole.ContentCreator, AccountStatus.Suspended, CreatorMonthlyPlanId)]
    [InlineData(UserRole.User, AccountStatus.Registered, ReadingPlanId)]
    [InlineData(UserRole.User, AccountStatus.Suspended, ReadingPlanId)]
    public async Task CreateTransactionAsync_AccountNotActive_ThrowsForbidden(UserRole role, AccountStatus status, int planId)
    {
        SeedMonthlyLineup();
        _store.Seed(new UserAccount { Id = 61, Role = role, Status = status, Email = "n@x.com" });

        await Assert.ThrowsAsync<ForbiddenException>(
            () => _sut.CreateTransactionAsync(61, new CreatePaymentTransactionRequestDto { PlanId = planId }));
    }

    [Fact]
    public async Task CreateTransactionAsync_PendingSubmitPlan_BlocksAnotherCreatorMonthlyPlan()
    {
        SeedMonthlyLineup();
        await _sut.CreateTransactionAsync(CreatorId, new CreatePaymentTransactionRequestDto { PlanId = SubmitPlanId });

        await Assert.ThrowsAsync<ConflictException>(
            () => _sut.CreateTransactionAsync(CreatorId, new CreatePaymentTransactionRequestDto { PlanId = CreatorMonthlyPlanId }));
    }

    [Fact]
    public async Task UpdatePlanAsync_CanChangeSubmitCredits_AndKeepsThemWhenOmitted()
    {
        SeedMonthlyLineup();
        await _sut.UpdatePlanAsync(AdminId, CreatorMonthlyPlanId, new UpdateSubscriptionPlanRequestDto
        {
            Name = "Gói Creator", PriceVnd = 109000, AiCredits = 8, IsActive = true, SubmitCredits = 25
        });
        var kept = await _sut.UpdatePlanAsync(AdminId, CreatorMonthlyPlanId, new UpdateSubscriptionPlanRequestDto
        {
            Name = "Gói Creator", PriceVnd = 109000, AiCredits = 8, IsActive = true
        });

        Assert.Equal((25, 25), (Plan(CreatorMonthlyPlanId).SubmitCredits, kept.SubmitCredits));
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdatePlanAsync(AdminId, CreatorMonthlyPlanId,
            new UpdateSubscriptionPlanRequestDto { Name = "Gói Creator", PriceVnd = 109000, AiCredits = 8, IsActive = true, SubmitCredits = -1 }));
    }

    // ---------- HandleWebhookAsync ----------

    [Fact]
    public async Task HandleWebhookAsync_PendingPastExpiry_AmountMatches_SetsExpiredLogsLateTransferWithoutPlan()
    {
        var transaction = SeedTransaction(CreativePlanId, expiresAt: DateTime.UtcNow.AddSeconds(-1));
        object? after = null;
        _auditLogWriter.Setup(writer => writer.LogAsync(It.IsAny<int?>(), "PaymentLateTransfer", nameof(PaymentTransaction), transaction.Id, It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .Callback((int? _, string _, string _, int _, object? _, object? value, CancellationToken _) => after = value);
        await _sut.HandleWebhookAsync("ok", new SePayWebhookPayloadDto { Content = transaction.TransactionCode, TransferAmount = transaction.Amount });
        Assert.Equal(PaymentStatus.Expired, transaction.Status);
        Assert.Null(transaction.PaidAt);
        VerifyNoPlanApplied();
        _notificationService.VerifyNoOtherCalls();
        VerifyAudit("PaymentLateTransfer", Times.Once());
        var afterJson = System.Text.Json.JsonSerializer.Serialize(after);
        Assert.Contains($"\"receivedAmount\":{transaction.Amount}", afterJson);
        Assert.Contains("\"status\":\"Expired\"", afterJson);
    }

    [Fact]
    public async Task HandleWebhookAsync_PendingPastExpiry_AmountDiffers_SetsExpiredNotMismatch()
    {
        var transaction = SeedTransaction(CreativePlanId, expiresAt: DateTime.UtcNow.AddSeconds(-1));
        object? after = null;
        _auditLogWriter.Setup(writer => writer.LogAsync(It.IsAny<int?>(), "PaymentLateTransfer", nameof(PaymentTransaction), transaction.Id, It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .Callback((int? _, string _, string _, int _, object? _, object? value, CancellationToken _) => after = value);
        await _sut.HandleWebhookAsync("ok", new SePayWebhookPayloadDto { Content = transaction.TransactionCode, TransferAmount = 1 });
        Assert.Equal(PaymentStatus.Expired, transaction.Status);
        Assert.Contains("\"receivedAmount\":1", System.Text.Json.JsonSerializer.Serialize(after));
        VerifyAudit("PaymentLateTransfer", Times.Once());
        VerifyNoPlanApplied();
    }

    [Fact]
    public async Task HandleWebhookAsync_RecentlyExpired_LogsLateTransferWithoutStateChange()
    {
        var transaction = SeedTransaction(CreativePlanId, PaymentStatus.Expired, expiresAt: DateTime.UtcNow.AddDays(-2));
        await _sut.HandleWebhookAsync("ok", new SePayWebhookPayloadDto { Content = transaction.TransactionCode, TransferAmount = transaction.Amount });
        Assert.Equal(PaymentStatus.Expired, transaction.Status);
        VerifyAudit("PaymentLateTransfer", Times.Once());
        VerifyNoPlanApplied();
    }

    [Fact]
    public async Task HandleWebhookAsync_ExpiredBeyondLookback_NoOp()
    {
        var transaction = SeedTransaction(CreativePlanId, PaymentStatus.Expired, expiresAt: DateTime.UtcNow.AddDays(-8));
        await _sut.HandleWebhookAsync("ok", new SePayWebhookPayloadDto { Content = transaction.TransactionCode, TransferAmount = transaction.Amount });
        VerifyAudit("PaymentLateTransfer", Times.Never());
    }

    [Fact]
    public async Task HandleWebhookAsync_PendingAndExpiredBothMatch_HandlesPending()
    {
        var pending = SeedTransaction(CreativePlanId, code: "SEPAYDUPLICATE");
        var expired = SeedTransaction(CreativePlanId, PaymentStatus.Expired, expiresAt: DateTime.UtcNow.AddDays(-1), code: "SEPAYDUPLICATE");
        await _sut.HandleWebhookAsync("ok", new SePayWebhookPayloadDto { Content = pending.TransactionCode, TransferAmount = pending.Amount });
        Assert.Equal(PaymentStatus.Paid, pending.Status);
        Assert.Equal(PaymentStatus.Expired, expired.Status);
        VerifyPlanApplied(pending, Times.Once());
    }

    [Fact]
    public async Task HandleWebhookAsync_InvalidAuth_ThrowsUnauthorized()
    {
        var transaction = SeedTransaction(CreativePlanId);
        _webhookAuthenticator.Setup(auth => auth.IsValid(It.IsAny<string?>())).Returns(false);

        await Assert.ThrowsAsync<UnauthorizedException>(() => _sut.HandleWebhookAsync(
            "bad", new SePayWebhookPayloadDto { Content = transaction.TransactionCode, TransferAmount = 99000 }));

        Assert.Equal(PaymentStatus.Pending, transaction.Status);
        VerifyNoPlanApplied();
    }

    [Fact]
    public async Task HandleWebhookAsync_NoMatchingTransactionCode_NoOp()
    {
        var transaction = SeedTransaction(CreativePlanId);

        await _sut.HandleWebhookAsync("ok", new SePayWebhookPayloadDto { Content = "chuyen khoan khac", TransferAmount = 99000 });

        Assert.Equal(PaymentStatus.Pending, transaction.Status);
        VerifyNoPlanApplied();
    }

    [Fact]
    public async Task HandleWebhookAsync_AmountMatches_MarksPaidNotifiesAndAppliesPlan()
    {
        var transaction = SeedTransaction(CreativePlanId, code: "SEPAYABCDEF0123");

        await _sut.HandleWebhookAsync("ok", new SePayWebhookPayloadDto
        {
            Content = "MBVCB 123 sepayabcdef0123 chuyen tien", TransferAmount = 99000, ReferenceCode = "FT-001"
        });

        Assert.Equal((PaymentStatus.Paid, "FT-001"), (transaction.Status, transaction.SepayTransactionId));
        Assert.NotNull(transaction.PaidAt);
        _notificationService.Verify(
            service => service.CreateAsync(
                ParentId, NotificationType.PaymentConfirmed, It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Once);
        VerifyAudit("PaymentPaidViaWebhook", Times.Once());
        VerifyPlanApplied(transaction, Times.Once());
    }

    [Fact]
    public async Task HandleWebhookAsync_AmountMismatch_SetsMismatchWithoutNotificationOrPlan()
    {
        var transaction = SeedTransaction(CreativePlanId);

        await _sut.HandleWebhookAsync("ok", new SePayWebhookPayloadDto { Content = transaction.TransactionCode, TransferAmount = 90000 });

        Assert.Equal(PaymentStatus.MismatchAmount, transaction.Status);
        Assert.Null(transaction.PaidAt);
        _notificationService.VerifyNoOtherCalls();
        VerifyAudit("PaymentMismatchAmount", Times.Once());
        VerifyNoPlanApplied();
    }

    [Theory]
    [InlineData(PaymentStatus.Paid)]
    [InlineData(PaymentStatus.MismatchAmount)]
    public async Task HandleWebhookAsync_SecondTransferForSettledTransaction_LogsExtraTransferOnly(PaymentStatus status)
    {
        var transaction = SeedTransaction(CreativePlanId, status);
        transaction.SepayTransactionId = "FT-001";
        object? after = null;
        _auditLogWriter.Setup(writer => writer.LogAsync(It.IsAny<int?>(), "PaymentExtraTransfer", nameof(PaymentTransaction), transaction.Id, It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .Callback((int? _, string _, string _, int _, object? _, object? value, CancellationToken _) => after = value);

        await _sut.HandleWebhookAsync("ok", new SePayWebhookPayloadDto { Content = transaction.TransactionCode, TransferAmount = 99000, ReferenceCode = "FT-002" });

        Assert.Equal((status, "FT-001"), (transaction.Status, transaction.SepayTransactionId));
        VerifyAudit("PaymentExtraTransfer", Times.Once());
        var json = System.Text.Json.JsonSerializer.Serialize(after);
        Assert.Contains("\"receivedAmount\":99000", json);
        Assert.Contains("\"referenceCode\":\"FT-002\"", json);
        _notificationService.VerifyNoOtherCalls();
        VerifyNoPlanApplied();
    }

    [Theory]
    [InlineData(99000)]
    [InlineData(90000)]
    public async Task HandleWebhookAsync_SameTransferSentAgain_IsNotLoggedAsExtra(int amount)
    {
        var transaction = SeedTransaction(CreativePlanId);
        var payload = new SePayWebhookPayloadDto { Content = transaction.TransactionCode, TransferAmount = amount, ReferenceCode = "FT-001" };

        await _sut.HandleWebhookAsync("ok", payload);
        await _sut.HandleWebhookAsync("ok", payload);

        VerifyAudit("PaymentExtraTransfer", Times.Never());
    }

    [Fact]
    public async Task HandleWebhookAsync_ExtraTransferBeyondLookback_IsNotLogged()
    {
        var transaction = SeedTransaction(CreativePlanId, PaymentStatus.Paid, expiresAt: DateTime.UtcNow.AddDays(-8));

        await _sut.HandleWebhookAsync("ok", new SePayWebhookPayloadDto { Content = transaction.TransactionCode, TransferAmount = 99000, ReferenceCode = "FT-002" });

        VerifyAudit("PaymentExtraTransfer", Times.Never());
    }

    [Fact]
    public async Task HandleWebhookAsync_TransactionAlreadyPaid_IsIdempotentNoOp()
    {
        var transaction = SeedTransaction(CreativePlanId, PaymentStatus.Paid);

        await _sut.HandleWebhookAsync("ok", new SePayWebhookPayloadDto { Content = transaction.TransactionCode, TransferAmount = 99000 });

        _notificationService.VerifyNoOtherCalls();
        VerifyNoPlanApplied();
    }

    [Fact]
    public async Task HandleWebhookAsync_ApplyThrows_StaysPaidAndWritesCreditFailedAudit()
    {
        var transaction = SeedTransaction(CreativePlanId);
        _subscriptionService
            .Setup(service => service.ApplyPaidTransactionAsync(
                It.IsAny<PaymentTransaction>(), It.IsAny<SubscriptionPlan>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("db down"));
        object? auditState = null;
        _auditLogWriter
            .Setup(writer => writer.LogAsync(
                It.IsAny<int?>(), "PaymentCreditFailed", nameof(PaymentTransaction), transaction.Id,
                It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .Callback((int? _, string _, string _, int _, object? _, object? after, CancellationToken _) => auditState = after);

        await _sut.HandleWebhookAsync("ok", new SePayWebhookPayloadDto { Content = transaction.TransactionCode, TransferAmount = 99000 });

        Assert.Equal(PaymentStatus.Paid, transaction.Status);
        Assert.Contains("ApplyPlanThrew", System.Text.Json.JsonSerializer.Serialize(auditState));
        Assert.Contains("db down", System.Text.Json.JsonSerializer.Serialize(auditState));
    }

    /// <summary>Trang của người mua tải lại lượt ngay khi nhận thông báo, nên gói phải được áp trước.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PaymentConfirmed_IsSentAfterPlanIsApplied(bool viaWebhook)
    {
        var transaction = SeedTransaction(CreativePlanId);
        var steps = new List<string>();
        _subscriptionService
            .Setup(service => service.ApplyPaidTransactionAsync(
                It.IsAny<PaymentTransaction>(), It.IsAny<SubscriptionPlan>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Callback(() => steps.Add("apply"));
        _notificationService
            .Setup(service => service.CreateAsync(
                ParentId, NotificationType.PaymentConfirmed, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback(() => steps.Add("notify"))
            .ReturnsAsync(new NotificationDto());

        if (viaWebhook)
        {
            await _sut.HandleWebhookAsync("ok", new SePayWebhookPayloadDto { Content = transaction.TransactionCode, TransferAmount = transaction.Amount });
        }
        else
        {
            await _sut.MarkPaidManuallyAsync(AdminId, transaction.Id);
        }

        Assert.Equal(["apply", "notify"], steps);
    }

    /// <summary>Áp gói lỗi thì tiền vẫn đã nhận, người mua vẫn được báo.</summary>
    [Fact]
    public async Task HandleWebhookAsync_ApplyThrows_StillSendsPaymentConfirmed()
    {
        var transaction = SeedTransaction(CreativePlanId);
        _subscriptionService
            .Setup(service => service.ApplyPaidTransactionAsync(
                It.IsAny<PaymentTransaction>(), It.IsAny<SubscriptionPlan>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("db down"));

        await _sut.HandleWebhookAsync("ok", new SePayWebhookPayloadDto { Content = transaction.TransactionCode, TransferAmount = transaction.Amount });

        _notificationService.Verify(
            service => service.CreateAsync(
                ParentId, NotificationType.PaymentConfirmed, It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task HandleWebhookAsync_PlanMissing_StaysPaidAndWritesCreditFailedAudit()
    {
        var transaction = SeedTransaction(CreativePlanId);
        Plan(CreativePlanId).IsDeleted = true;

        await _sut.HandleWebhookAsync("ok", new SePayWebhookPayloadDto { Content = transaction.TransactionCode, TransferAmount = 99000 });

        Assert.Equal(PaymentStatus.Paid, transaction.Status);
        VerifyAudit("PaymentCreditFailed", Times.Once());
        VerifyNoPlanApplied();
    }

    // ---------- ListMismatchedAsync / MarkPaidManuallyAsync ----------

    [Fact]
    public async Task ListMismatchedAsync_ReturnsOnlyMismatchedTransactions()
    {
        SeedTransaction(ReadingPlanId);
        var mismatched = SeedTransaction(CreativePlanId, PaymentStatus.MismatchAmount);
        SeedTransaction(AddOnPlanId, PaymentStatus.Paid);

        var result = await _sut.ListMismatchedAsync();

        var only = Assert.Single(result);
        Assert.Equal((mismatched.Id, "Gói Sáng tạo", "MismatchAmount"), (only.Id, only.PlanName, only.Status));
    }

    [Fact]
    public async Task MarkPaidManuallyAsync_NotFound_ThrowsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.MarkPaidManuallyAsync(AdminId, 999));
    }

    [Fact]
    public async Task MarkPaidManuallyAsync_AlreadyPaid_ThrowsConflict()
    {
        var transaction = SeedTransaction(CreativePlanId, PaymentStatus.Paid);

        await Assert.ThrowsAsync<ConflictException>(() => _sut.MarkPaidManuallyAsync(AdminId, transaction.Id));

        VerifyNoPlanApplied();
    }

    [Theory]
    [InlineData(PaymentStatus.MismatchAmount)]
    [InlineData(PaymentStatus.Expired)]
    [InlineData(PaymentStatus.Pending)]
    public async Task MarkPaidManuallyAsync_NotYetPaid_SetsPaidWritesAuditNotifiesAndAppliesPlan(PaymentStatus status)
    {
        var transaction = SeedTransaction(CreativePlanId, status);

        var result = await _sut.MarkPaidManuallyAsync(AdminId, transaction.Id);

        Assert.Equal(PaymentStatus.Paid, transaction.Status);
        Assert.NotNull(transaction.PaidAt);
        Assert.Equal(("Paid", "Gói Sáng tạo"), (result.Status, result.PlanName));
        _auditLogWriter.Verify(
            writer => writer.LogAsync(
                AdminId, "PaymentMarkedPaidManually", nameof(PaymentTransaction), transaction.Id,
                It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _notificationService.Verify(
            service => service.CreateAsync(
                ParentId, NotificationType.PaymentConfirmed, It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Once);
        VerifyPlanApplied(transaction, Times.Once());
    }

    [Fact]
    public async Task MarkPaidManuallyAsync_ApplyThrows_StaysPaidReturnsDtoAndWritesAuditLog()
    {
        var transaction = SeedTransaction(AddOnPlanId, PaymentStatus.MismatchAmount);
        _subscriptionService
            .Setup(service => service.ApplyPaidTransactionAsync(
                It.IsAny<PaymentTransaction>(), It.IsAny<SubscriptionPlan>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("db down"));

        var result = await _sut.MarkPaidManuallyAsync(AdminId, transaction.Id);

        Assert.Equal(("Paid", "Add-on"), (result.Status, result.PlanName));
        VerifyAudit("PaymentCreditFailed", Times.Once());
    }

    // ---------- Admin: ListAllTransactionsAsync ----------

    [Fact]
    public async Task ListAllTransactionsAsync_ReturnsEveryPayersNewestFirstWithPayerInfo()
    {
        var now = DateTime.UtcNow;
        var older = SeedTransaction(ReadingPlanId, PaymentStatus.Paid, createdAt: now.AddDays(-3));
        var newer = SeedTransaction(CreativePlanId, payerUserId: OtherParentId, createdAt: now.AddDays(-1));

        var result = await _sut.ListAllTransactionsAsync(new AdminTransactionQueryDto());

        Assert.Equal([newer.Id, older.Id], result.Items.Select(item => item.Id));
        Assert.Equal(2, result.TotalCount);
        Assert.Equal(
            (OtherParentId, "p2@x.com", "Phụ huynh Hai", "Gói Sáng tạo", "Creative"),
            (result.Items[0].PayerUserId, result.Items[0].PayerEmail, result.Items[0].PayerName, result.Items[0].PlanName, result.Items[0].PlanType));
    }

    [Fact]
    public async Task ListAllTransactionsAsync_FiltersByStatus()
    {
        var pending = SeedTransaction(CreativePlanId);
        SeedTransaction(ReadingPlanId, PaymentStatus.Paid);
        SeedTransaction(AddOnPlanId, PaymentStatus.Expired);

        var result = await _sut.ListAllTransactionsAsync(new AdminTransactionQueryDto { Status = "pending" });

        Assert.Equal(pending.Id, Assert.Single(result.Items).Id);
    }

    [Fact]
    public async Task ListAllTransactionsAsync_InvalidStatus_ThrowsBadRequest()
    {
        await Assert.ThrowsAsync<BadRequestException>(
            () => _sut.ListAllTransactionsAsync(new AdminTransactionQueryDto { Status = "Done" }));
    }

    [Fact]
    public async Task ListAllTransactionsAsync_StalePendingKeepsStoredStatusAndQr()
    {
        SeedTransaction(CreativePlanId, expiresAt: DateTime.UtcNow.AddMinutes(-30));

        var result = await _sut.ListAllTransactionsAsync(new AdminTransactionQueryDto());

        var only = Assert.Single(result.Items);
        Assert.Equal("Pending", only.Status);
        Assert.NotNull(only.QrCodeUrl);
    }

    [Theory]
    [InlineData("abcdef")]
    [InlineData("  SEPAYABC  ")]
    [InlineData("P2@X")]
    [InlineData("parent_TWO")]
    public async Task ListAllTransactionsAsync_SearchMatchesCodeOrPayerCaseInsensitive(string search)
    {
        var match = SeedTransaction(CreativePlanId, payerUserId: OtherParentId, code: "SEPAYABCDEF0123");
        SeedTransaction(ReadingPlanId, code: "SEPAYZZZZZZ9999");

        var result = await _sut.ListAllTransactionsAsync(new AdminTransactionQueryDto { Search = search });

        Assert.Equal(match.Id, Assert.Single(result.Items).Id);
    }

    [Theory]
    [InlineData("%", 0)]
    [InlineData("pa_ent", 0)]
    [InlineData("   ", 2)]
    [InlineData("", 2)]
    public async Task ListAllTransactionsAsync_SearchWithWildcardsOrBlank_IsLiteral(string search, int expected)
    {
        SeedTransaction(CreativePlanId, payerUserId: OtherParentId, code: "SEPAYABCDEF0123");
        SeedTransaction(ReadingPlanId, code: "SEPAYZZZZZZ9999");

        var result = await _sut.ListAllTransactionsAsync(new AdminTransactionQueryDto { Search = search });

        Assert.Equal(expected, result.TotalCount);
    }

    [Fact]
    public async Task ListAllTransactionsAsync_ClampsPaging()
    {
        for (var index = 0; index < 3; index++) SeedTransaction(ReadingPlanId, PaymentStatus.Expired);

        var result = await _sut.ListAllTransactionsAsync(new AdminTransactionQueryDto { PageIndex = 0, PageSize = 100000 });

        Assert.Equal((1, 100, 3), (result.PageIndex, result.PageSize, result.Items.Count));
    }

    // ---------- Admin: gói ----------

    [Fact]
    public async Task ListAllPlansAsync_IncludesInactiveAndLegacy()
    {
        var result = await _sut.ListAllPlansAsync();

        Assert.Equal(
            ["1:Legacy:User:False", "2:Reading:User:True", "3:Creative:User:True", "4:AddOn:User:True", "5:CreatorPack:Creator:True"],
            result.Select(plan => $"{plan.Id}:{plan.PlanType}:{plan.Audience}:{plan.IsActive}"));
    }

    [Fact]
    public async Task UpdatePlanAsync_ChangesFieldsAndWritesAudit()
    {
        var result = await _sut.UpdatePlanAsync(AdminId, CreativePlanId, new UpdateSubscriptionPlanRequestDto
        {
            Name = "  Gói Sáng tạo Plus ", PriceVnd = 109000, AiCredits = 5, IsActive = true
        });

        var plan = Plan(CreativePlanId);
        Assert.Equal(("Gói Sáng tạo Plus", 109000, 5, true, PlanType.Creative), (plan.Name, plan.PriceVnd, plan.AiCredits, plan.IsActive, plan.PlanType));
        Assert.NotNull(plan.UpdatedAt);
        Assert.Equal(("Gói Sáng tạo Plus", 109000, 5, "Creative"), (result.Name, result.PriceVnd, result.AiCredits, result.PlanType));
        _auditLogWriter.Verify(
            writer => writer.LogAsync(
                AdminId, "SubscriptionPlanUpdated", nameof(SubscriptionPlan), CreativePlanId,
                It.IsNotNull<object?>(), It.IsNotNull<object?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory]
    [InlineData("", 99000, 4)]
    [InlineData("   ", 99000, 4)]
    [InlineData("Gói", 0, 4)]
    [InlineData("Gói", -1, 4)]
    [InlineData("Gói", 99000, -1)]
    public async Task UpdatePlanAsync_InvalidInput_ThrowsBadRequestAndChangesNothing(string name, int price, int credits)
    {
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdatePlanAsync(
            AdminId, CreativePlanId,
            new UpdateSubscriptionPlanRequestDto { Name = name, PriceVnd = price, AiCredits = credits, IsActive = true }));

        Assert.Equal(("Gói Sáng tạo", 99000, 4), (Plan(CreativePlanId).Name, Plan(CreativePlanId).PriceVnd, Plan(CreativePlanId).AiCredits));
    }

    [Fact]
    public async Task UpdatePlanAsync_NameLongerThan150_ThrowsBadRequest()
    {
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdatePlanAsync(
            AdminId, CreativePlanId,
            new UpdateSubscriptionPlanRequestDto { Name = new string('a', 151), PriceVnd = 99000, AiCredits = 4, IsActive = true }));
    }

    [Fact]
    public async Task UpdatePlanAsync_ActivatingLegacyPlan_ThrowsBadRequest()
    {
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdatePlanAsync(
            AdminId, LegacyPlanId,
            new UpdateSubscriptionPlanRequestDto { Name = "Personal", PriceVnd = 49000, AiCredits = 50, IsActive = true }));

        Assert.False(Plan(LegacyPlanId).IsActive);
    }

    [Fact]
    public async Task UpdatePlanAsync_PlanNotFound_ThrowsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.UpdatePlanAsync(
            AdminId, 999, new UpdateSubscriptionPlanRequestDto { Name = "x", PriceVnd = 1, AiCredits = 0, IsActive = true }));
    }

    [Fact]
    public async Task UpdatePlanAsync_DeactivatedPlan_DisappearsFromBuyerList()
    {
        await _sut.UpdatePlanAsync(AdminId, ReadingPlanId, new UpdateSubscriptionPlanRequestDto
        {
            Name = "Gói Đọc", PriceVnd = 49000, AiCredits = 0, IsActive = false
        });

        var forBuyers = await _sut.ListActivePlansAsync(ParentId);

        Assert.DoesNotContain(forBuyers, plan => plan.Id == ReadingPlanId);
        await Assert.ThrowsAsync<BadRequestException>(
            () => _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = ReadingPlanId }));
    }

    [Fact]
    public async Task UpdatePlanAsync_DoesNotTouchExistingPendingTransaction_NewPurchaseUsesNewValues()
    {
        var before = await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = CreativePlanId });

        await _sut.UpdatePlanAsync(AdminId, CreativePlanId, new UpdateSubscriptionPlanRequestDto
        {
            Name = "Gói Sáng tạo", PriceVnd = 120000, AiCredits = 6, IsActive = true
        });
        var after = await _sut.CreateTransactionAsync(OtherParentId, new CreatePaymentTransactionRequestDto { PlanId = CreativePlanId });

        var stored = _store.Items<PaymentTransaction>();
        var oldTransaction = stored.Single(item => item.Id == before.Id);
        var newTransaction = stored.Single(item => item.Id == after.Id);
        Assert.Equal((99000, (int?)4), (oldTransaction.Amount, oldTransaction.AiCredits));
        Assert.Equal((120000, (int?)6), (newTransaction.Amount, newTransaction.AiCredits));
    }

    // ---------- ListMyTransactionsAsync ----------

    [Fact]
    public async Task ListMyTransactionsAsync_ReturnsOnlyOwnNewestFirst()
    {
        var now = DateTime.UtcNow;
        var oldest = SeedTransaction(ReadingPlanId, PaymentStatus.Expired, createdAt: now.AddDays(-30));
        SeedTransaction(CreativePlanId, PaymentStatus.Paid, payerUserId: OtherParentId, createdAt: now.AddDays(-2));
        var newest = SeedTransaction(AddOnPlanId, PaymentStatus.Paid, createdAt: now.AddDays(-1));
        var middle = SeedTransaction(CreativePlanId, PaymentStatus.Paid, createdAt: now.AddDays(-9));

        var result = await _sut.ListMyTransactionsAsync(ParentId, pageIndex: 1, pageSize: 20);

        Assert.Equal([newest.Id, middle.Id, oldest.Id], result.Items.Select(item => item.Id));
        Assert.Equal(3, result.TotalCount);
        Assert.Equal(("Add-on", "AddOn", newest.CreatedAt), (result.Items[0].PlanName, result.Items[0].PlanType, result.Items[0].CreatedAt));
    }

    [Fact]
    public async Task ListMyTransactionsAsync_Pages()
    {
        var now = DateTime.UtcNow;
        for (var day = 1; day <= 5; day++)
        {
            SeedTransaction(ReadingPlanId, PaymentStatus.Expired, createdAt: now.AddDays(-day));
        }

        var result = await _sut.ListMyTransactionsAsync(ParentId, pageIndex: 2, pageSize: 2);

        Assert.Equal((5, 2, 2), (result.TotalCount, result.PageIndex, result.Items.Count));
        Assert.Equal(now.AddDays(-3), result.Items[0].CreatedAt);
    }

    [Fact]
    public async Task ListMyTransactionsAsync_QrOnlyForUnexpiredPending()
    {
        var now = DateTime.UtcNow;
        var live = SeedTransaction(CreativePlanId, expiresAt: now.AddMinutes(5), createdAt: now.AddMinutes(-10));
        var stale = SeedTransaction(ReadingPlanId, expiresAt: now.AddMinutes(-1), createdAt: now.AddMinutes(-16));
        var paid = SeedTransaction(AddOnPlanId, PaymentStatus.Paid, createdAt: now.AddDays(-1));

        var result = await _sut.ListMyTransactionsAsync(ParentId, pageIndex: 1, pageSize: 20);

        var byId = result.Items.ToDictionary(item => item.Id);
        Assert.Equal(("Pending", "https://qr.sepay.vn/img?seed=1"), (byId[live.Id].Status, byId[live.Id].QrCodeUrl));
        Assert.Equal(("Expired", (string?)null), (byId[stale.Id].Status, byId[stale.Id].QrCodeUrl));
        Assert.Equal(("Paid", (string?)null), (byId[paid.Id].Status, byId[paid.Id].QrCodeUrl));
    }

    // ---------- F-17: tạo gói và quyền lợi ----------

    private static PlanBenefitsInputDto ReadingBenefits() => new()
    {
        MaxChildProfiles = 3, WeeklyNewLibraryStories = null, CanCopyRoadmapTemplates = true, ReadAloudPerMonth = 30, WritingAssistPerDay = 8
    };

    private static CreateSubscriptionPlanRequestDto NewPlan(
        string audience = "User", string type = "Reading", int price = 59000, int credits = 0,
        PlanBenefitsInputDto? benefits = null, string name = "Gói Đọc Năm") => new()
    {
        Name = name, Audience = audience, PlanType = type, PriceVnd = price, AiCredits = credits,
        IsActive = true, Benefits = benefits ?? ReadingBenefits()
    };

    [Fact]
    public async Task CreatePlan_ValidReading_SavesWithBenefitsAndAudits()
    {
        var result = await _sut.CreatePlanAsync(AdminId, NewPlan());

        var plan = Plan(result.Id);
        Assert.Equal(("Gói Đọc Năm", PlanType.Reading, PlanAudience.User, 59000, true),
            (plan.Name, plan.PlanType, plan.Audience, plan.PriceVnd, plan.IsActive));
        Assert.Equal((3, (int?)null, true, (int?)30, 8),
            (plan.MaxChildProfiles, plan.WeeklyNewLibraryStories, plan.CanCopyRoadmapTemplates, plan.ReadAloudPerMonth, plan.WritingAssistPerDay));
        Assert.Equal(3, result.Benefits!.MaxChildProfiles);
        _auditLogWriter.Verify(
            writer => writer.LogAsync(
                AdminId, "SubscriptionPlanCreated", nameof(SubscriptionPlan), result.Id,
                null, It.IsNotNull<object?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    public static TheoryData<CreateSubscriptionPlanRequestDto> InvalidNewPlans => new()
    {
        NewPlan(audience: "User", type: "CreatorPack"),
        NewPlan(audience: "Creator", type: "Reading"),
        NewPlan(type: "Legacy"),
        NewPlan(type: "Unknown"),
        NewPlan(audience: "Moderator"),
        NewPlan(price: 0),
        NewPlan(credits: -1),
        NewPlan(benefits: new PlanBenefitsInputDto { MaxChildProfiles = 0, WritingAssistPerDay = 5 }),
        NewPlan(benefits: new PlanBenefitsInputDto { MaxChildProfiles = 2, WritingAssistPerDay = -1 }),
        NewPlan(benefits: new PlanBenefitsInputDto { MaxChildProfiles = 2, WeeklyNewLibraryStories = -1 }),
        NewPlan(name: " "),
        NewPlan(name: new string('a', 151))
    };

    [Theory]
    [MemberData(nameof(InvalidNewPlans))]
    public async Task CreatePlan_Rejects(CreateSubscriptionPlanRequestDto request)
    {
        var count = _store.Items<SubscriptionPlan>().Count;

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreatePlanAsync(AdminId, request));

        Assert.Equal(count, _store.Items<SubscriptionPlan>().Count);
    }

    [Fact]
    public async Task CreatePlan_CyclePlanWithoutBenefits_ThrowsBadRequest()
    {
        var request = NewPlan();
        request.Benefits = null;

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreatePlanAsync(AdminId, request));
    }

    [Fact]
    public async Task CreatePlan_AddOn_IgnoresBenefits()
    {
        var result = await _sut.CreatePlanAsync(AdminId, NewPlan(type: "AddOn", price: 19000, credits: 1));

        var plan = Plan(result.Id);
        Assert.Equal((0, (int?)null, false, (int?)null, 0),
            (plan.MaxChildProfiles, plan.WeeklyNewLibraryStories, plan.CanCopyRoadmapTemplates, plan.ReadAloudPerMonth, plan.WritingAssistPerDay));
        Assert.Null(result.Benefits);
    }

    [Fact]
    public async Task CreatePlan_CreatorMonthly_KeepsSubmitCredits()
    {
        var request = NewPlan(audience: "Creator", type: "CreatorMonthly", price: 149000, credits: 10);
        request.SubmitCredits = 30;

        var result = await _sut.CreatePlanAsync(AdminId, request);

        Assert.Equal((PlanAudience.Creator, 30), (Plan(result.Id).Audience, Plan(result.Id).SubmitCredits));
    }

    [Fact]
    public async Task UpdatePlan_WithBenefits_UpdatesAndAuditsBenefitFields()
    {
        object? after = null;
        _auditLogWriter.Setup(writer => writer.LogAsync(AdminId, "SubscriptionPlanUpdated", nameof(SubscriptionPlan), ReadingPlanId,
                It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .Callback<int?, string, string, int, object?, object?, CancellationToken>((_, _, _, _, _, a, _) => after = a)
            .Returns(Task.CompletedTask);

        await _sut.UpdatePlanAsync(AdminId, ReadingPlanId, new UpdateSubscriptionPlanRequestDto
        {
            Name = "Gói Đọc", PriceVnd = 49000, AiCredits = 0, IsActive = true, Benefits = ReadingBenefits()
        });

        Assert.Equal((3, 8), (Plan(ReadingPlanId).MaxChildProfiles, Plan(ReadingPlanId).WritingAssistPerDay));
        Assert.Contains("MaxChildProfiles", System.Text.Json.JsonSerializer.Serialize(after));
    }

    [Fact]
    public async Task UpdatePlan_WithoutBenefits_KeepsExistingBenefits()
    {
        var plan = Plan(ReadingPlanId);
        plan.MaxChildProfiles = 4;
        plan.CanCopyRoadmapTemplates = true;

        await _sut.UpdatePlanAsync(AdminId, ReadingPlanId, new UpdateSubscriptionPlanRequestDto
        {
            Name = "Gói Đọc", PriceVnd = 55000, AiCredits = 0, IsActive = true
        });

        Assert.Equal((4, true, 55000), (plan.MaxChildProfiles, plan.CanCopyRoadmapTemplates, plan.PriceVnd));
    }

    [Fact]
    public async Task UpdatePlan_InvalidBenefits_ThrowsBadRequest()
    {
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdatePlanAsync(AdminId, ReadingPlanId, new UpdateSubscriptionPlanRequestDto
        {
            Name = "Gói Đọc", PriceVnd = 49000, AiCredits = 0, IsActive = true,
            Benefits = new PlanBenefitsInputDto { MaxChildProfiles = 0, WritingAssistPerDay = 5 }
        }));
    }

    [Fact]
    public async Task ListActivePlans_IncludesBenefitsForCyclePlans()
    {
        Plan(ReadingPlanId).MaxChildProfiles = 4;

        var plans = await _sut.ListActivePlansAsync(ParentId);

        Assert.Equal(4, plans.Single(plan => plan.Id == ReadingPlanId).Benefits!.MaxChildProfiles);
        Assert.Null(plans.Single(plan => plan.Id == AddOnPlanId).Benefits);
    }

    // ---------- Gói bổ sung có quyền lợi, quy tắc R1–R8 (spec 2026-12-12-plan-addon-benefits) ----------

    private static CreateSubscriptionPlanRequestDto NewAddOn(
        int credits = 0, AddOnBenefitsDto? addOn = null, string name = "Thêm hồ sơ") => new()
    {
        Name = name, Audience = "User", PlanType = "AddOn", PriceVnd = 19000, AiCredits = credits,
        IsActive = true, AddOnBenefits = addOn
    };

    private static UpdateSubscriptionPlanRequestDto AddOnUpdate(int credits = 2, AddOnBenefitsDto? addOn = null, int? submit = null) => new()
    {
        Name = "Add-on", PriceVnd = 29000, AiCredits = credits, IsActive = true, AddOnBenefits = addOn, SubmitCredits = submit
    };

    [Fact]
    public async Task CreatePlan_AddOnChildOnly_Succeeds()
    {
        var result = await _sut.CreatePlanAsync(AdminId, NewAddOn(addOn: new AddOnBenefitsDto { ChildProfiles = 1 }));

        var plan = Plan(result.Id);
        Assert.Equal((1, 0, 0, 0), (plan.AddOnChildProfiles, plan.AddOnLibraryStories, plan.AddOnWritingAssistPerDay, plan.AiCredits));
        Assert.Equal(1, result.AddOnBenefits!.ChildProfiles);
        Assert.Null(result.Benefits);
    }

    [Fact]
    public async Task CreatePlan_AddOnAllZero_Throws()
    {
        var error = await Assert.ThrowsAsync<BadRequestException>(
            () => _sut.CreatePlanAsync(AdminId, NewAddOn(addOn: new AddOnBenefitsDto())));

        Assert.Equal("Gói bổ sung phải cộng thêm ít nhất một quyền lợi.", error.Message);
    }

    [Fact]
    public async Task CreatePlan_AddOnWithoutAddOnBenefits_TreatsAsZero()
    {
        var result = await _sut.CreatePlanAsync(AdminId, NewAddOn(credits: 2));

        var plan = Plan(result.Id);
        Assert.Equal((2, 0, 0, 0), (plan.AiCredits, plan.AddOnChildProfiles, plan.AddOnLibraryStories, plan.AddOnWritingAssistPerDay));
    }

    [Fact]
    public async Task CreatePlan_CreatorMonthlyNoCredits_Throws()
    {
        var request = NewPlan(audience: "Creator", type: "CreatorMonthly", price: 149000, credits: 0);
        request.SubmitCredits = 0;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreatePlanAsync(AdminId, request));

        Assert.Equal("Gói nhà sáng tạo phải có lượt AI hoặc lượt gửi duyệt.", error.Message);
    }

    [Fact]
    public async Task CreatePlan_DuplicateName_Throws()
    {
        var count = _store.Items<SubscriptionPlan>().Count;

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.CreatePlanAsync(AdminId, NewPlan(name: "  gói đọc ")));

        Assert.Equal("Tên gói đã tồn tại.", error.Message);
        Assert.Equal(count, _store.Items<SubscriptionPlan>().Count);
    }

    [Fact]
    public async Task CreatePlan_DuplicateNameOfInactivePlan_Throws()
    {
        await Assert.ThrowsAsync<ConflictException>(() => _sut.CreatePlanAsync(AdminId, NewPlan(name: "PERSONAL")));
    }

    [Fact]
    public async Task UpdatePlan_KeepsOwnName_Succeeds()
    {
        var result = await _sut.UpdatePlanAsync(AdminId, ReadingPlanId, new UpdateSubscriptionPlanRequestDto
        {
            Name = " GÓI ĐỌC ", PriceVnd = 49000, AiCredits = 0, IsActive = true
        });

        Assert.Equal("GÓI ĐỌC", result.Name);
    }

    [Fact]
    public async Task UpdatePlan_RenameToOtherPlanName_Throws()
    {
        await Assert.ThrowsAsync<ConflictException>(() => _sut.UpdatePlanAsync(AdminId, ReadingPlanId, new UpdateSubscriptionPlanRequestDto
        {
            Name = "gói sáng tạo", PriceVnd = 49000, AiCredits = 0, IsActive = true
        }));

        Assert.Equal("Gói Đọc", Plan(ReadingPlanId).Name);
    }

    [Fact]
    public async Task CreatePlan_ReadingWithAddOnBenefits_Throws()
    {
        var request = NewPlan();
        request.AddOnBenefits = new AddOnBenefitsDto { ChildProfiles = 1 };

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreatePlanAsync(AdminId, request));

        Assert.Equal("Gói Đọc không có trường AddOnBenefits.", error.Message);
    }

    [Fact]
    public async Task CreatePlan_ReadingWithSubmitCredits_Throws()
    {
        var request = NewPlan();
        request.SubmitCredits = 5;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreatePlanAsync(AdminId, request));

        Assert.Equal("Gói Đọc không có trường SubmitCredits.", error.Message);
    }

    [Fact]
    public async Task UpdatePlan_ParentAddOn_RejectsSubmitCredits()
    {
        var error = await Assert.ThrowsAsync<BadRequestException>(
            () => _sut.UpdatePlanAsync(AdminId, AddOnPlanId, AddOnUpdate(credits: 5, submit: 5)));

        Assert.Equal(ParentSubmitRetiredMessage, error.Message);
        Assert.Equal(0, Plan(AddOnPlanId).SubmitCredits);
    }

    [Fact]
    public async Task UpdatePlan_AddOnWithZeroSubmitCredits_IsIgnored()
    {
        await _sut.UpdatePlanAsync(AdminId, AddOnPlanId, AddOnUpdate(credits: 3, submit: 0));

        Assert.Equal((3, 0), (Plan(AddOnPlanId).AiCredits, Plan(AddOnPlanId).SubmitCredits));
    }

    public static TheoryData<CreateSubscriptionPlanRequestDto> OverCapPlans => new()
    {
        NewPlan(price: 100_000_001),
        NewPlan(credits: 100_001),
        NewPlan(benefits: new PlanBenefitsInputDto { MaxChildProfiles = 21, WritingAssistPerDay = 5 }),
        NewPlan(benefits: new PlanBenefitsInputDto { MaxChildProfiles = 2, WritingAssistPerDay = 1_001 }),
        NewPlan(benefits: new PlanBenefitsInputDto { MaxChildProfiles = 2, WeeklyNewLibraryStories = 10_001 }),
        NewPlan(benefits: new PlanBenefitsInputDto { MaxChildProfiles = 2, ReadAloudPerMonth = 10_001 }),
        NewAddOn(addOn: new AddOnBenefitsDto { ChildProfiles = 11 }),
        NewAddOn(addOn: new AddOnBenefitsDto { LibraryStories = 10_001 }),
        NewAddOn(addOn: new AddOnBenefitsDto { WritingAssistPerDay = 1_001 }),
        NewAddOn(credits: 1, addOn: new AddOnBenefitsDto { ChildProfiles = -1 })
    };

    [Theory]
    [MemberData(nameof(OverCapPlans))]
    public async Task CreatePlan_OverCaps_Throws(CreateSubscriptionPlanRequestDto request)
    {
        var count = _store.Items<SubscriptionPlan>().Count;

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreatePlanAsync(AdminId, request));

        Assert.Equal(count, _store.Items<SubscriptionPlan>().Count);
    }

    [Fact]
    public async Task CreatePlan_AtCaps_Succeeds()
    {
        var reading = await _sut.CreatePlanAsync(AdminId, NewPlan(price: 100_000_000, credits: 100_000,
            benefits: new PlanBenefitsInputDto { MaxChildProfiles = 20, WeeklyNewLibraryStories = 10_000, ReadAloudPerMonth = 10_000, WritingAssistPerDay = 1_000 }));
        var addOn = await _sut.CreatePlanAsync(AdminId, NewAddOn(addOn: new AddOnBenefitsDto
        {
            ChildProfiles = 10, LibraryStories = 10_000, WritingAssistPerDay = 1_000
        }));

        Assert.Equal((20, 10), (Plan(reading.Id).MaxChildProfiles, Plan(addOn.Id).AddOnChildProfiles));
    }

    [Fact]
    public async Task UpdatePlan_CreatorMonthlySubmitOver100k_Throws()
    {
        SeedMonthlyLineup();
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdatePlanAsync(AdminId, CreatorMonthlyPlanId,
            new UpdateSubscriptionPlanRequestDto { Name = "Gói nhà sáng tạo", PriceVnd = 99000, AiCredits = 6, IsActive = true, SubmitCredits = 100_001 }));
    }

    [Fact]
    public async Task UpdatePlan_CreatorMonthlyToNoCredits_Throws()
    {
        SeedMonthlyLineup();
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdatePlanAsync(AdminId, CreatorMonthlyPlanId,
            new UpdateSubscriptionPlanRequestDto { Name = "Gói nhà sáng tạo", PriceVnd = 99000, AiCredits = 0, IsActive = true, SubmitCredits = 0 }));

        Assert.Equal((3, 10), (Plan(CreatorMonthlyPlanId).AiCredits, Plan(CreatorMonthlyPlanId).SubmitCredits));
    }

    [Fact]
    public async Task UpdatePlan_AddOnAiToZeroWithNoExtras_Throws()
    {
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdatePlanAsync(AdminId, AddOnPlanId, AddOnUpdate(credits: 0)));

        Assert.Equal(2, Plan(AddOnPlanId).AiCredits);
    }

    [Fact]
    public async Task UpdatePlan_AddOnAiToZeroWithExistingExtras_Succeeds()
    {
        Plan(AddOnPlanId).AddOnChildProfiles = 1;

        await _sut.UpdatePlanAsync(AdminId, AddOnPlanId, AddOnUpdate(credits: 0));

        Assert.Equal((0, 1), (Plan(AddOnPlanId).AiCredits, Plan(AddOnPlanId).AddOnChildProfiles));
    }

    [Fact]
    public async Task UpdatePlan_AddOnBenefits_UpdatesColumns()
    {
        var result = await _sut.UpdatePlanAsync(AdminId, AddOnPlanId,
            AddOnUpdate(addOn: new AddOnBenefitsDto { ChildProfiles = 2, LibraryStories = 20, WritingAssistPerDay = 5 }));

        var plan = Plan(AddOnPlanId);
        Assert.Equal((2, 20, 5), (plan.AddOnChildProfiles, plan.AddOnLibraryStories, plan.AddOnWritingAssistPerDay));
        Assert.Equal((2, 20, 5), (result.AddOnBenefits!.ChildProfiles, result.AddOnBenefits.LibraryStories, result.AddOnBenefits.WritingAssistPerDay));
    }

    [Fact]
    public async Task UpdatePlan_AddOnBenefitsNull_KeepsExisting()
    {
        Plan(AddOnPlanId).AddOnChildProfiles = 1;
        Plan(AddOnPlanId).AddOnLibraryStories = 10;

        await _sut.UpdatePlanAsync(AdminId, AddOnPlanId, AddOnUpdate(credits: 4));

        Assert.Equal((4, 1, 10), (Plan(AddOnPlanId).AiCredits, Plan(AddOnPlanId).AddOnChildProfiles, Plan(AddOnPlanId).AddOnLibraryStories));
    }

    [Fact]
    public async Task UpdatePlan_AddOnInvalidBenefits_ChangesNothing()
    {
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdatePlanAsync(AdminId, AddOnPlanId,
            AddOnUpdate(credits: 7, addOn: new AddOnBenefitsDto { ChildProfiles = 11 })));

        Assert.Equal((2, 0, "Add-on"), (Plan(AddOnPlanId).AiCredits, Plan(AddOnPlanId).AddOnChildProfiles, Plan(AddOnPlanId).Name));
    }

    [Fact]
    public async Task UpdatePlan_ReadingWithAddOnBenefits_Throws()
    {
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdatePlanAsync(AdminId, ReadingPlanId, new UpdateSubscriptionPlanRequestDto
        {
            Name = "Gói Đọc", PriceVnd = 49000, AiCredits = 0, IsActive = true, AddOnBenefits = new AddOnBenefitsDto { ChildProfiles = 1 }
        }));
    }

    [Fact]
    public async Task UpdatePlan_AuditIncludesAddOnColumns()
    {
        object? after = null;
        _auditLogWriter.Setup(writer => writer.LogAsync(AdminId, "SubscriptionPlanUpdated", nameof(SubscriptionPlan), AddOnPlanId,
                It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .Callback<int?, string, string, int, object?, object?, CancellationToken>((_, _, _, _, _, a, _) => after = a)
            .Returns(Task.CompletedTask);

        await _sut.UpdatePlanAsync(AdminId, AddOnPlanId, AddOnUpdate(addOn: new AddOnBenefitsDto { ChildProfiles = 1 }));

        var json = System.Text.Json.JsonSerializer.Serialize(after);
        Assert.Contains("\"AddOnChildProfiles\":1", json);
        Assert.Contains("AddOnLibraryStories", json);
        Assert.Contains("AddOnWritingAssistPerDay", json);
    }

    [Fact]
    public async Task ListAllPlans_AddOnBenefitsOnlyForAddOn()
    {
        Plan(AddOnPlanId).AddOnChildProfiles = 1;

        var plans = await _sut.ListAllPlansAsync();

        Assert.Equal(1, plans.Single(plan => plan.Id == AddOnPlanId).AddOnBenefits!.ChildProfiles);
        Assert.All(plans.Where(plan => plan.Id != AddOnPlanId), plan => Assert.Null(plan.AddOnBenefits));
    }

    // ---------- Task 3: chốt quyền lợi trên giao dịch, khóa Add-on sát hạn ----------

    private const string AddOnCycleEndingReason = "Chu kỳ hiện tại sắp kết thúc. Hãy gia hạn gói trước khi mua Gói bổ sung.";

    private DateTime HasActivePlanEndingIn(TimeSpan remaining, int userId = ParentId)
    {
        var endAt = DateTime.UtcNow.Add(remaining);
        _subscriptionService
            .Setup(service => service.GetActiveAsync(userId, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserSubscription
            {
                UserId = userId, PlanId = ReadingPlanId, Status = SubscriptionStatus.Active,
                StartAt = endAt.AddMonths(-1), EndAt = endAt
            });
        return endAt;
    }

    private PaymentTransaction Stored(int id) => _store.Items<PaymentTransaction>().Single(item => item.Id == id);

    private void GiveReadingBenefits(int? readAloud = 30)
    {
        var plan = Plan(ReadingPlanId);
        plan.MaxChildProfiles = 4;
        plan.CanCopyRoadmapTemplates = true;
        plan.ReadAloudPerMonth = readAloud;
        plan.WritingAssistPerDay = 5;
        plan.WeeklyNewLibraryStories = 60;
    }

    [Fact]
    public async Task CreateTransaction_Reading_SnapshotsBenefits()
    {
        GiveReadingBenefits();

        var result = await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = ReadingPlanId });

        var stored = Stored(result.Id);
        Assert.True(stored.BenefitsSnapshotted);
        Assert.Equal(((int?)4, (bool?)true, (int?)30, (int?)5, (int?)60),
            (stored.MaxChildProfiles, stored.CanCopyRoadmapTemplates, stored.ReadAloudPerMonth, stored.WritingAssistPerDay, stored.NewLibraryStoriesLimit));
        Assert.Equal(((int?)null, (int?)null, (int?)null),
            (stored.AddOnChildProfiles, stored.AddOnLibraryStories, stored.AddOnWritingAssistPerDay));
    }

    [Fact]
    public async Task CreateTransaction_ReadingReadAloudNull_SnapshotsNullWithFlag()
    {
        GiveReadingBenefits(readAloud: null);

        var result = await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = ReadingPlanId });

        Assert.Equal((true, (int?)null), (Stored(result.Id).BenefitsSnapshotted, Stored(result.Id).ReadAloudPerMonth));
    }

    [Fact]
    public async Task CreateTransaction_PlanEditedAfterCreation_SnapshotUnchanged()
    {
        GiveReadingBenefits();
        var result = await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = ReadingPlanId });

        Plan(ReadingPlanId).MaxChildProfiles = 2;

        Assert.Equal(4, Stored(result.Id).MaxChildProfiles);
    }

    [Fact]
    public async Task CreateTransaction_AddOn_SnapshotsAddOnColumns()
    {
        HasActivePlan();
        var plan = Plan(AddOnPlanId);
        (plan.AddOnChildProfiles, plan.AddOnLibraryStories, plan.AddOnWritingAssistPerDay) = (1, 20, 5);

        var result = await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = AddOnPlanId });

        var stored = Stored(result.Id);
        Assert.Equal(((int?)1, (int?)20, (int?)5, (int?)2),
            (stored.AddOnChildProfiles, stored.AddOnLibraryStories, stored.AddOnWritingAssistPerDay, stored.AiCredits));
        Assert.False(stored.BenefitsSnapshotted);
        Assert.Null(stored.MaxChildProfiles);
    }

    [Fact]
    public async Task CreateTransaction_CreatorMonthly_NoBenefitSnapshot()
    {
        SeedMonthlyLineup();

        var result = await _sut.CreateTransactionAsync(CreatorId, new CreatePaymentTransactionRequestDto { PlanId = CreatorMonthlyPlanId });

        var stored = Stored(result.Id);
        Assert.False(stored.BenefitsSnapshotted);
        Assert.Equal(((int?)null, (int?)null), (stored.MaxChildProfiles, stored.AddOnChildProfiles));
    }

    [Fact]
    public async Task CreateTransaction_AddOnCycleEndsWithin15Min_Throws()
    {
        HasActivePlanEndingIn(TimeSpan.FromMinutes(10));

        var error = await Assert.ThrowsAsync<ConflictException>(
            () => _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = AddOnPlanId }));

        Assert.Equal(AddOnCycleEndingReason, error.Message);
        Assert.Empty(_store.Items<PaymentTransaction>());
    }

    [Fact]
    public async Task CreateTransaction_AddOnCycleEndsIn16Min_Succeeds()
    {
        HasActivePlanEndingIn(TimeSpan.FromMinutes(16));

        var result = await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = AddOnPlanId });

        Assert.Equal("Pending", result.Status);
    }

    [Fact]
    public async Task CreateTransaction_ReadingCycleEnding_NotBlocked()
    {
        HasActivePlanEndingIn(TimeSpan.FromMinutes(5));

        var result = await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = ReadingPlanId });

        Assert.Equal("Pending", result.Status);
    }

    [Fact]
    public async Task ListActivePlans_AddOn_HasBenefitsAndExpiry()
    {
        var endAt = HasActivePlanEndingIn(TimeSpan.FromDays(20));
        Plan(AddOnPlanId).AddOnChildProfiles = 1;

        var plans = await _sut.ListActivePlansAsync(ParentId);

        var addOn = plans.Single(plan => plan.Id == AddOnPlanId);
        Assert.Equal((true, 1, (DateTime?)endAt), (addOn.IsPurchasable, addOn.AddOnBenefits!.ChildProfiles, addOn.AddOnExpiresAt));
        Assert.All(plans.Where(plan => plan.Id != AddOnPlanId), plan => Assert.Equal(((AddOnBenefitsDto?)null, (DateTime?)null), (plan.AddOnBenefits, plan.AddOnExpiresAt)));
    }

    [Fact]
    public async Task ListActivePlans_AddOnCycleEnding_Locked()
    {
        HasActivePlanEndingIn(TimeSpan.FromMinutes(10));

        var addOn = (await _sut.ListActivePlansAsync(ParentId)).Single(plan => plan.Id == AddOnPlanId);

        Assert.Equal((false, AddOnCycleEndingReason, (DateTime?)null), (addOn.IsPurchasable, addOn.LockedReason, addOn.AddOnExpiresAt));
    }

    [Fact]
    public async Task ListActivePlans_AddOnNoCycle_KeepsExistingLockedReason()
    {
        var addOn = (await _sut.ListActivePlansAsync(ParentId)).Single(plan => plan.Id == AddOnPlanId);

        Assert.Equal((false, AddOnLockedReason, (DateTime?)null), (addOn.IsPurchasable, addOn.LockedReason, addOn.AddOnExpiresAt));
        Assert.NotNull(addOn.AddOnBenefits);
    }

    // ---------- Bộ gói tháng 2026-12-25 ----------

    private const string CreatorAddOnLockedReason = "Hãy đăng ký Gói Creator hoặc Gói Gửi duyệt trước khi mua thêm lượt.";

    [Theory]
    [InlineData(ParentId, null, ReadingPlanId, "New")]
    [InlineData(ParentId, ReadingPlanId, ReadingPlanId, "Renew")]
    [InlineData(ParentId, ReadingPlanId, FamilyPlanId, "Upgrade")]
    [InlineData(ParentId, FamilyPlanId, ReadingPlanId, "Switch")]
    [InlineData(ParentId, ReadingPlanId, CreativePlanId, "Upgrade")]
    [InlineData(ParentId, FamilyPlanId, CreativePlanId, "Upgrade")]
    [InlineData(ParentId, CreativePlanId, FamilyPlanId, "Switch")]
    [InlineData(ParentId, ReadingPlanId, AddOnPlanId, null)]
    [InlineData(CreatorId, null, SubmitPlanId, "New")]
    [InlineData(CreatorId, SubmitPlanId, CreatorMonthlyPlanId, "Upgrade")]
    [InlineData(CreatorId, CreatorMonthlyPlanId, SubmitPlanId, "Switch")]
    [InlineData(CreatorId, CreatorMonthlyPlanId, CreatorAddOnPlanId, null)]
    public async Task ListActivePlans_ChangeType_FollowsRules(int userId, int? currentPlanId, int planId, string? expected)
    {
        SeedMonthlyLineup();
        if (currentPlanId is { } current) HasActivePlan(userId, current);

        var plans = await _sut.ListActivePlansAsync(userId);

        Assert.Equal(expected, plans.Single(plan => plan.Id == planId).ChangeType);
    }

    [Fact]
    public async Task ListActivePlans_CurrentPlanStoppedSelling_StillDecidesTheUpgrade()
    {
        SeedMonthlyLineup();
        HasActivePlan();
        Plan(ReadingPlanId).IsActive = false;

        var plans = await _sut.ListActivePlansAsync(ParentId);

        Assert.Equal("Upgrade", plans.Single(plan => plan.Id == FamilyPlanId).ChangeType);
    }

    [Fact]
    public async Task ListActivePlans_AiCreditsValidDays_OnlyForParentAiAddOn()
    {
        SeedMonthlyLineup();
        _store.Seed(new SubscriptionPlan { Id = 25, Name = "Thêm lượt đọc", PlanType = PlanType.AddOn, PriceVnd = 19000, AddOnLibraryStories = 20 });
        _store.Seed(new SubscriptionPlan { Id = 26, Name = "Thêm lượt AI", PlanType = PlanType.AddOn, Audience = PlanAudience.Creator, PriceVnd = 39000, AiCredits = 1 });

        // Chưa có gói tháng: gói bổ sung đang bị khóa nhưng vẫn phải trả số ngày.
        var parent = await _sut.ListActivePlansAsync(ParentId);
        Assert.False(parent.Single(plan => plan.Id == AddOnPlanId).IsPurchasable);
        Assert.Equal([AddOnPlanId], parent.Where(plan => plan.AiCreditsValidDays != null).Select(plan => plan.Id));
        Assert.Equal(90, parent.Single(plan => plan.Id == AddOnPlanId).AiCreditsValidDays);

        Assert.All(await _sut.ListActivePlansAsync(CreatorId), plan => Assert.Null(plan.AiCreditsValidDays));
    }

    [Fact]
    public async Task ListActivePlans_SortsMonthlyFirstThenPrice()
    {
        SeedMonthlyLineup();
        _store.Seed(new SubscriptionPlan { Id = 25, Name = "Thêm lượt đọc", PlanType = PlanType.AddOn, PriceVnd = 19000, AddOnLibraryStories = 20 });

        var plans = await _sut.ListActivePlansAsync(ParentId);

        Assert.Equal([ReadingPlanId, FamilyPlanId, CreativePlanId, 25, AddOnPlanId], plans.Select(plan => plan.Id));
    }

    [Fact]
    public async Task CreateTransaction_CreatorPack_ThrowsBadRequest()
    {
        var error = await Assert.ThrowsAsync<BadRequestException>(
            () => _sut.CreateTransactionAsync(CreatorId, new CreatePaymentTransactionRequestDto { PlanId = CreatorPackPlanId }));

        Assert.Equal("Gói này hiện không còn hoạt động.", error.Message);
        Assert.Empty(_store.Items<PaymentTransaction>());
    }

    [Fact]
    public async Task CreatorAddOn_WithoutMonthlyPlan_IsLockedAndCannotBeBought()
    {
        SeedMonthlyLineup();

        var addOn = (await _sut.ListActivePlansAsync(CreatorId)).Single(plan => plan.Id == CreatorAddOnPlanId);
        Assert.Equal((false, CreatorAddOnLockedReason, (DateTime?)null), (addOn.IsPurchasable, addOn.LockedReason, addOn.AddOnExpiresAt));

        var error = await Assert.ThrowsAsync<ConflictException>(
            () => _sut.CreateTransactionAsync(CreatorId, new CreatePaymentTransactionRequestDto { PlanId = CreatorAddOnPlanId }));
        Assert.Equal(CreatorAddOnLockedReason, error.Message);
    }

    [Fact]
    public async Task CreatorAddOn_WithMonthlyPlan_CanBeBought_AndSnapshotsSubmitCredits()
    {
        SeedMonthlyLineup();
        HasActivePlan(CreatorId, SubmitPlanId);

        var addOn = (await _sut.ListActivePlansAsync(CreatorId)).Single(plan => plan.Id == CreatorAddOnPlanId);
        var result = await _sut.CreateTransactionAsync(CreatorId, new CreatePaymentTransactionRequestDto { PlanId = CreatorAddOnPlanId });

        Assert.True(addOn.IsPurchasable);
        Assert.NotNull(addOn.AddOnExpiresAt);
        Assert.Equal(((int?)0, (int?)5), (Stored(result.Id).AiCredits, Stored(result.Id).SubmitCredits));
    }

    [Theory]
    [InlineData(20, 0, 25)]
    [InlineData(20, 1, 25)]
    [InlineData(0, 1, null)]
    public async Task CreateTransaction_AddOnFundPercent_FollowsSettingsOnlyWhenSellingReads(int reads, int ai, int? expected)
    {
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, ReadingFundPercent = 30, CreativeFundPercent = 20, AddOnFundPercent = 25 });
        HasActivePlan();
        Plan(AddOnPlanId).AddOnLibraryStories = reads;
        Plan(AddOnPlanId).AiCredits = ai;

        var result = await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = AddOnPlanId });

        Assert.Equal(expected, Stored(result.Id).AddOnFundPercent);
    }

    [Fact]
    public async Task CreateTransaction_AddOnRateChange_AffectsOnlyNewTransactions()
    {
        var settings = _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, ReadingFundPercent = 30, CreativeFundPercent = 20, AddOnFundPercent = 25 });
        HasActivePlan();
        Plan(AddOnPlanId).AddOnLibraryStories = 20;
        var first = Stored((await BuyAsync(AddOnPlanId, null)).Id);
        first.Status = PaymentStatus.Paid;
        first.PaidAt = DateTime.UtcNow;

        settings.AddOnFundPercent = 0;
        var second = Stored((await BuyAsync(AddOnPlanId, null)).Id);

        Assert.Equal(((int?)25, (int?)0), (first.AddOnFundPercent, second.AddOnFundPercent));
    }

    [Theory]
    [InlineData(ParentId, ReadingPlanId)]
    [InlineData(CreatorId, CreatorMonthlyPlanId)]
    [InlineData(CreatorId, CreatorAddOnPlanId)]
    public async Task CreateTransaction_OtherPlans_HaveNoAddOnFundPercent(int payerId, int planId)
    {
        SeedMonthlyLineup();
        HasActivePlan(CreatorId, SubmitPlanId);

        var result = await _sut.CreateTransactionAsync(payerId, new CreatePaymentTransactionRequestDto { PlanId = planId });

        Assert.Null(Stored(result.Id).AddOnFundPercent);
    }

    [Theory]
    [InlineData(ParentId, ReadingPlanId, 30)]
    [InlineData(ParentId, FamilyPlanId, 30)]
    [InlineData(ParentId, CreativePlanId, 20)]
    [InlineData(CreatorId, CreatorMonthlyPlanId, null)]
    [InlineData(CreatorId, CreatorAddOnPlanId, null)]
    public async Task CreateTransaction_CycleFundPercent_SnapshotsSettingsOnlyForParentMonthlyPlans(int payerId, int planId, int? expected)
    {
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, ReadingFundPercent = 30, CreativeFundPercent = 20, AddOnFundPercent = 25 });
        SeedMonthlyLineup();
        HasActivePlan(CreatorId, SubmitPlanId);

        var result = await _sut.CreateTransactionAsync(payerId, new CreatePaymentTransactionRequestDto { PlanId = planId });

        Assert.Equal((expected, (int?)null), (Stored(result.Id).CycleFundPercent, Stored(result.Id).AddOnFundPercent));
    }

    [Theory]
    [InlineData(20, 0)]
    [InlineData(0, 1)]
    public async Task CreateTransaction_ParentAddOn_HasNoCycleFundPercent(int reads, int ai)
    {
        HasActivePlan();
        Plan(AddOnPlanId).AddOnLibraryStories = reads;
        Plan(AddOnPlanId).AiCredits = ai;

        var result = await _sut.CreateTransactionAsync(ParentId, new CreatePaymentTransactionRequestDto { PlanId = AddOnPlanId });

        Assert.Null(Stored(result.Id).CycleFundPercent);
    }

    [Fact]
    public async Task CreateTransaction_RenewalAfterRateChange_UsesNewRate_AndKeepsTheOldTransactionRate()
    {
        var settings = _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, ReadingFundPercent = 30, CreativeFundPercent = 20 });
        var first = Stored((await BuyAsync(CreativePlanId, null)).Id);
        first.Status = PaymentStatus.Paid;
        first.PaidAt = DateTime.UtcNow;
        HasActivePlan(planId: CreativePlanId);
        settings.CreativeFundPercent = 15;

        var renewal = Stored((await BuyAsync(CreativePlanId, null)).Id);

        Assert.Equal(((int?)20, (int?)15), (first.CycleFundPercent, renewal.CycleFundPercent));
    }

    private static CreateSubscriptionPlanRequestDto NewCreatorAddOn(int credits, int submit, AddOnBenefitsDto? addOn = null) => new()
    {
        Name = "Thêm lượt mới", Audience = "Creator", PlanType = "AddOn", PriceVnd = 19000, AiCredits = credits,
        SubmitCredits = submit, IsActive = true, AddOnBenefits = addOn
    };

    [Fact]
    public async Task CreatePlan_CreatorAddOnSellingOnlySubmits_Succeeds()
    {
        var result = await _sut.CreatePlanAsync(AdminId, NewCreatorAddOn(0, 5));

        Assert.Equal((PlanType.AddOn, PlanAudience.Creator, 5),
            (Plan(result.Id).PlanType, Plan(result.Id).Audience, Plan(result.Id).SubmitCredits));
    }

    [Fact]
    public async Task CreatePlan_CreatorAddOnSellingNothing_Throws()
    {
        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreatePlanAsync(AdminId, NewCreatorAddOn(0, 0)));

        Assert.Equal("Gói bổ sung phải cộng thêm ít nhất một quyền lợi.", error.Message);
    }

    [Fact]
    public async Task CreatePlan_CreatorAddOnWithParentBenefits_Throws()
    {
        var error = await Assert.ThrowsAsync<BadRequestException>(
            () => _sut.CreatePlanAsync(AdminId, NewCreatorAddOn(1, 0, new AddOnBenefitsDto { LibraryStories = 20 })));

        Assert.Equal("Gói bổ sung của nhà sáng tạo chỉ có lượt AI và lượt gửi duyệt.", error.Message);
    }

    [Fact]
    public async Task CreatePlan_CreatorPack_ThrowsBadRequest()
    {
        var request = NewPlan(audience: "Creator", type: "CreatorPack", price: 149000, credits: 10);

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreatePlanAsync(AdminId, request));

        Assert.Equal("Gói nhà sáng tạo mua một lần đã ngừng bán.", error.Message);
    }

    [Fact]
    public async Task UpdatePlan_CreatorAddOn_ChangesSubmitCredits_AndRejectsParentBenefits()
    {
        SeedMonthlyLineup();
        UpdateSubscriptionPlanRequestDto Update(AddOnBenefitsDto? addOn) => new()
        {
            Name = "Thêm lượt gửi duyệt", PriceVnd = 19000, AiCredits = 0, SubmitCredits = 7, IsActive = true, AddOnBenefits = addOn
        };

        await Assert.ThrowsAsync<BadRequestException>(
            () => _sut.UpdatePlanAsync(AdminId, CreatorAddOnPlanId, Update(new AddOnBenefitsDto { ChildProfiles = 1 })));
        Assert.Equal(5, Plan(CreatorAddOnPlanId).SubmitCredits);

        await _sut.UpdatePlanAsync(AdminId, CreatorAddOnPlanId, Update(null));
        Assert.Equal(7, Plan(CreatorAddOnPlanId).SubmitCredits);
    }

    [Fact]
    public async Task UpdatePlan_CreatorPack_CanBeEditedButNotSoldAgain()
    {
        UpdateSubscriptionPlanRequestDto Update(bool active) => new()
        {
            Name = "Gói Creator (mua một lần)", PriceVnd = 99000, AiCredits = 6, IsActive = active
        };

        await _sut.UpdatePlanAsync(AdminId, CreatorPackPlanId, Update(false));
        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdatePlanAsync(AdminId, CreatorPackPlanId, Update(true)));

        Assert.Equal("Gói nhà sáng tạo mua một lần đã ngừng bán.", error.Message);
        Assert.Equal((false, 20), (Plan(CreatorPackPlanId).IsActive, Plan(CreatorPackPlanId).SubmitCredits));
    }

    // ---------- Mua theo số lượng, giảm giá (spec 2026-12-25-addon-quantity-discount) ----------

    private const int AiPlanId = 30;
    private const int ReadsPlanId = 31;
    private const string SingleKindMessage =
        "Chỉ Gói bổ sung của phụ huynh bán một loại lượt (truyện AI, lượt đọc hoặc lượt gửi duyệt) mới cho mua nhiều.";

    private void SeedQuantityPlans()
    {
        _store.Seed(new SubscriptionPlan
        {
            Id = AiPlanId, Name = "Thêm truyện AI", PlanType = PlanType.AddOn, PriceVnd = 45000, AiCredits = 1, MaxQuantity = 20,
            QuantityDiscounts = """[{"minQuantity":3,"discountPercent":5},{"minQuantity":5,"discountPercent":8},{"minQuantity":10,"discountPercent":10}]"""
        });
        _store.Seed(new SubscriptionPlan
        {
            Id = ReadsPlanId, Name = "Thêm lượt đọc", PlanType = PlanType.AddOn, PriceVnd = 19000, AddOnLibraryStories = 20, MaxQuantity = 10,
            QuantityDiscounts = """[{"minQuantity":3,"discountPercent":5},{"minQuantity":5,"discountPercent":10}]"""
        });
    }

    private Task<PaymentTransactionDto> BuyAsync(int planId, int? quantity, int payerId = ParentId) =>
        _sut.CreateTransactionAsync(payerId, new CreatePaymentTransactionRequestDto { PlanId = planId, Quantity = quantity });

    [Fact]
    public async Task CreateTransaction_AiQuantity_SnapshotsTotalAndCredits()
    {
        SeedQuantityPlans();
        HasActivePlan();

        var result = await BuyAsync(AiPlanId, 5);

        Assert.Equal((207000, 5, 8), (result.Amount, result.Quantity, result.DiscountPercent));
        var stored = Stored(result.Id);
        Assert.Equal((207000, 5, 8, (int?)5, (int?)0),
            (stored.Amount, stored.Quantity, stored.DiscountPercent, stored.AiCredits, stored.AddOnLibraryStories));
        _qrUrlBuilder.Verify(builder => builder.BuildQrCodeUrl(207000, stored.TransactionCode), Times.Once);
    }

    [Fact]
    public async Task CreateTransaction_ReadsQuantity_SnapshotsReadsAndFundPercent()
    {
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, ReadingFundPercent = 30, CreativeFundPercent = 20 });
        SeedQuantityPlans();
        HasActivePlan();

        var stored = Stored((await BuyAsync(ReadsPlanId, 3)).Id);

        Assert.Equal((54000, 5, (int?)0, (int?)60, (int?)30),
            (stored.Amount, stored.DiscountPercent, stored.AiCredits, stored.AddOnLibraryStories, stored.AddOnFundPercent));
    }

    [Fact]
    public async Task CreateTransaction_NoQuantity_BuysOne()
    {
        SeedQuantityPlans();
        HasActivePlan();

        var stored = Stored((await BuyAsync(AiPlanId, null)).Id);

        Assert.Equal((45000, 1, 0, (int?)1), (stored.Amount, stored.Quantity, stored.DiscountPercent, stored.AiCredits));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(21)]
    public async Task CreateTransaction_QuantityOutOfRange_Throws(int quantity)
    {
        SeedQuantityPlans();
        HasActivePlan();

        var error = await Assert.ThrowsAsync<BadRequestException>(() => BuyAsync(AiPlanId, quantity));

        Assert.Equal("Số lượng phải từ 1 đến 20.", error.Message);
        Assert.Empty(_store.Items<PaymentTransaction>());
    }

    [Theory]
    [InlineData(ParentId, ReadingPlanId)]
    [InlineData(CreatorId, CreatorAddOnPlanId)]
    public async Task CreateTransaction_QuantityTwo_OnSingleUnitPlans_Throws(int payerId, int planId)
    {
        SeedMonthlyLineup();
        HasActivePlan(CreatorId, SubmitPlanId);

        var error = await Assert.ThrowsAsync<BadRequestException>(() => BuyAsync(planId, 2, payerId));

        Assert.Equal("Số lượng phải từ 1 đến 1.", error.Message);
    }

    [Fact]
    public async Task CreateTransaction_PlanRepricedLater_KeepsSnapshot()
    {
        SeedQuantityPlans();
        HasActivePlan();
        var result = await BuyAsync(AiPlanId, 5);

        (Plan(AiPlanId).PriceVnd, Plan(AiPlanId).QuantityDiscounts) = (60000, null);

        var listed = Assert.Single((await _sut.ListMyTransactionsAsync(ParentId, 1, 10)).Items);
        Assert.Equal((result.Id, 207000, 5, 8), (listed.Id, listed.Amount, listed.Quantity, listed.DiscountPercent));
        var admin = Assert.Single((await _sut.ListAllTransactionsAsync(new AdminTransactionQueryDto())).Items);
        Assert.Equal((5, 8), (admin.Quantity, admin.DiscountPercent));
    }

    [Fact]
    public async Task ListActivePlans_ReturnsQuantityRules()
    {
        SeedQuantityPlans();

        var plans = await _sut.ListActivePlansAsync(ParentId);

        var ai = plans.Single(plan => plan.Id == AiPlanId);
        Assert.Equal(20, ai.MaxQuantity);
        Assert.Equal([(3, 5), (5, 8), (10, 10)], ai.QuantityDiscounts.Select(tier => (tier.MinQuantity, tier.DiscountPercent)));
        var reading = plans.Single(plan => plan.Id == ReadingPlanId);
        Assert.Equal(1, reading.MaxQuantity);
        Assert.Empty(reading.QuantityDiscounts);
    }

    private static List<QuantityDiscountDto> Tiers(params (int Min, int Percent)[] tiers) =>
        tiers.Select(tier => new QuantityDiscountDto { MinQuantity = tier.Min, DiscountPercent = tier.Percent }).ToList();

    private static UpdateSubscriptionPlanRequestDto QuantityUpdate(
        int? max, List<QuantityDiscountDto>? tiers, int price = 45000, int credits = 1, AddOnBenefitsDto? addOn = null,
        string name = "Thêm truyện AI") => new()
    {
        Name = name, PriceVnd = price, AiCredits = credits, IsActive = true, AddOnBenefits = addOn,
        MaxQuantity = max, QuantityDiscounts = tiers
    };

    public static TheoryData<UpdateSubscriptionPlanRequestDto, string> InvalidQuantityRules => new()
    {
        { QuantityUpdate(0, Tiers()), "Số lượng tối đa phải từ 1 đến 100." },
        { QuantityUpdate(101, Tiers()), "Số lượng tối đa phải từ 1 đến 100." },
        { QuantityUpdate(20, Tiers((2, 1), (3, 2), (4, 3), (5, 4), (6, 5), (7, 6))), "Gói chỉ có tối đa 5 bậc giảm giá." },
        { QuantityUpdate(20, Tiers((1, 5))), "Số lượng của bậc giảm phải từ 2 đến số lượng tối đa." },
        { QuantityUpdate(20, Tiers((21, 5))), "Số lượng của bậc giảm phải từ 2 đến số lượng tối đa." },
        { QuantityUpdate(4, null), "Số lượng của bậc giảm phải từ 2 đến số lượng tối đa." },
        { QuantityUpdate(20, Tiers((3, 0))), "Mức giảm phải từ 1% đến 50%." },
        { QuantityUpdate(20, Tiers((3, 51))), "Mức giảm phải từ 1% đến 50%." },
        { QuantityUpdate(20, Tiers((3, 8), (5, 5))), "Bậc sau phải có số lượng và mức giảm lớn hơn bậc trước." },
        { QuantityUpdate(20, Tiers((3, 5), (3, 8))), "Bậc sau phải có số lượng và mức giảm lớn hơn bậc trước." },
        { QuantityUpdate(20, Tiers((5, 50))), "Mức giảm này làm mua 5 rẻ hơn mua 4." },
        { QuantityUpdate(20, Tiers(), price: 10_000_000), "Tổng tiền một lần mua không được vượt quá 100.000.000đ." },
        { QuantityUpdate(20, Tiers(), credits: 6_000), "Tổng số lượt một lần mua vượt giới hạn cho phép." },
        { QuantityUpdate(20, Tiers(), credits: 0, addOn: new AddOnBenefitsDto { LibraryStories = 600 }), "Tổng số lượt một lần mua vượt giới hạn cho phép." },
        { QuantityUpdate(20, null, addOn: new AddOnBenefitsDto { LibraryStories = 20 }), SingleKindMessage },
        // Không gửi hai trường mới nhưng thêm quyền lợi thứ hai: vẫn kiểm trên giá trị đang có.
        { QuantityUpdate(null, null, addOn: new AddOnBenefitsDto { ChildProfiles = 1 }), SingleKindMessage }
    };

    [Theory]
    [MemberData(nameof(InvalidQuantityRules))]
    public async Task UpdatePlan_InvalidQuantityRules_ThrowsAndPlanUnchanged(UpdateSubscriptionPlanRequestDto request, string message)
    {
        SeedQuantityPlans();
        var before = Plan(AiPlanId).QuantityDiscounts;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdatePlanAsync(AdminId, AiPlanId, request));

        Assert.Equal(message, error.Message);
        var plan = Plan(AiPlanId);
        Assert.Equal((45000, 1, 0, 0, 20, before),
            (plan.PriceVnd, plan.AiCredits, plan.AddOnChildProfiles, plan.AddOnLibraryStories, plan.MaxQuantity, plan.QuantityDiscounts));
    }

    [Fact]
    public async Task QuantityRules_OnMonthlyAndCreatorPlans_Throw()
    {
        SeedMonthlyLineup();

        var reading = await Assert.ThrowsAsync<BadRequestException>(
            () => _sut.UpdatePlanAsync(AdminId, ReadingPlanId, QuantityUpdate(2, null, 49000, 0, name: "Gói Đọc")));
        var creator = await Assert.ThrowsAsync<BadRequestException>(
            () => _sut.UpdatePlanAsync(AdminId, CreatorAddOnPlanId, QuantityUpdate(2, null, 19000, 0, name: "Thêm lượt gửi duyệt")));
        var tiersOnly = await Assert.ThrowsAsync<BadRequestException>(
            () => _sut.UpdatePlanAsync(AdminId, ReadingPlanId, QuantityUpdate(null, Tiers((2, 5)), 49000, 0, name: "Gói Đọc")));

        Assert.All([reading, creator, tiersOnly], error => Assert.Equal(SingleKindMessage, error.Message));
    }

    [Fact]
    public async Task UpdatePlan_SecondBenefit_WithQuantityReset_Succeeds()
    {
        SeedQuantityPlans();

        await _sut.UpdatePlanAsync(AdminId, AiPlanId, QuantityUpdate(1, Tiers(), addOn: new AddOnBenefitsDto { ChildProfiles = 1 }));

        Assert.Equal((1, 1, (string?)null), (Plan(AiPlanId).AddOnChildProfiles, Plan(AiPlanId).MaxQuantity, Plan(AiPlanId).QuantityDiscounts));
    }

    [Fact]
    public async Task UpdatePlan_QuantityFieldsNull_KeepsExisting()
    {
        SeedQuantityPlans();

        var result = await _sut.UpdatePlanAsync(AdminId, AiPlanId, QuantityUpdate(null, null, price: 50000));

        Assert.Equal((50000, 20, 3), (result.PriceVnd, result.MaxQuantity, result.QuantityDiscounts.Count));
    }

    [Fact]
    public async Task UpdatePlan_EmptyDiscounts_ClearsTiers()
    {
        SeedQuantityPlans();

        var result = await _sut.UpdatePlanAsync(AdminId, AiPlanId, QuantityUpdate(null, Tiers()));

        Assert.Equal(20, result.MaxQuantity);
        Assert.Empty(result.QuantityDiscounts);
        Assert.Null(Plan(AiPlanId).QuantityDiscounts);
    }

    [Fact]
    public async Task CreatePlan_ReadPackWithTiers_Succeeds()
    {
        var request = NewAddOn(addOn: new AddOnBenefitsDto { LibraryStories = 20 }, name: "Thêm lượt đọc");
        (request.MaxQuantity, request.QuantityDiscounts) = (10, Tiers((3, 5), (5, 10)));

        var result = await _sut.CreatePlanAsync(AdminId, request);

        Assert.Equal((10, 2), (result.MaxQuantity, result.QuantityDiscounts.Count));
        Assert.Equal("""[{"minQuantity":3,"discountPercent":5},{"minQuantity":5,"discountPercent":10}]""", Plan(result.Id).QuantityDiscounts);
    }

    [Fact]
    public async Task CreatePlan_InvalidQuantityRules_Throws()
    {
        var request = NewAddOn(addOn: new AddOnBenefitsDto { ChildProfiles = 1 });
        request.MaxQuantity = 2;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreatePlanAsync(AdminId, request));

        Assert.Equal(SingleKindMessage, error.Message);
    }

    [Fact]
    public async Task UpdatePlan_AuditIncludesQuantityRules()
    {
        SeedQuantityPlans();
        object? before = null, after = null;
        _auditLogWriter.Setup(writer => writer.LogAsync(AdminId, "SubscriptionPlanUpdated", nameof(SubscriptionPlan), AiPlanId,
                It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .Callback<int?, string, string, int, object?, object?, CancellationToken>((_, _, _, _, b, a, _) => (before, after) = (b, a))
            .Returns(Task.CompletedTask);

        await _sut.UpdatePlanAsync(AdminId, AiPlanId, QuantityUpdate(8, Tiers((2, 3))));

        var (beforeJson, afterJson) = (System.Text.Json.JsonSerializer.Serialize(before), System.Text.Json.JsonSerializer.Serialize(after));
        Assert.Contains("\"MaxQuantity\":20", beforeJson);
        Assert.Contains("\"MaxQuantity\":8", afterJson);
        Assert.Contains("QuantityDiscounts", afterJson);
    }

    // ---------- Ngừng bán lượt gửi duyệt cho phụ huynh (spec 2026-12-26-remove-parent-community-sharing) ----------

    private const int SubmitsPlanId = 32;
    private const string ParentSubmitRetiredMessage = "Gói bổ sung của phụ huynh không còn bán lượt gửi duyệt.";

    private void SeedRetiredSubmitsPlan() => _store.Seed(new SubscriptionPlan
    {
        Id = SubmitsPlanId, Name = "Thêm lượt gửi duyệt truyện", PlanType = PlanType.AddOn, PriceVnd = 4000, SubmitCredits = 1,
        MaxQuantity = 25, IsActive = false
    });

    private static CreateSubscriptionPlanRequestDto NewSubmitAddOn(string audience, int credits = 0, int max = 1) => new()
    {
        Name = "Gói lượt gửi duyệt thử", Audience = audience, PlanType = "AddOn", PriceVnd = 19000, AiCredits = credits,
        SubmitCredits = 1, IsActive = true, MaxQuantity = max
    };

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Parent_add_on_with_submit_credits_cannot_be_created(int aiCredits)
    {
        var count = _store.Items<SubscriptionPlan>().Count;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreatePlanAsync(AdminId, NewSubmitAddOn("User", aiCredits)));

        Assert.Equal(ParentSubmitRetiredMessage, error.Message);
        Assert.Equal(count, _store.Items<SubscriptionPlan>().Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Existing_parent_submit_add_on_cannot_be_updated_or_reactivated(bool isActive)
    {
        SeedRetiredSubmitsPlan();
        var request = QuantityUpdate(null, null, 5000, 0, name: "Thêm lượt gửi duyệt truyện");
        request.IsActive = isActive;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdatePlanAsync(AdminId, SubmitsPlanId, request));

        Assert.Equal(ParentSubmitRetiredMessage, error.Message);
        Assert.Equal((false, 4000), (Plan(SubmitsPlanId).IsActive, Plan(SubmitsPlanId).PriceVnd));
    }

    [Fact]
    public async Task Creator_add_on_with_submit_credits_still_works()
    {
        var plan = Plan((await _sut.CreatePlanAsync(AdminId, NewSubmitAddOn("Creator"))).Id);
        Assert.Equal(1, plan.SubmitCredits);

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreatePlanAsync(AdminId, NewSubmitAddOn("Creator", max: 5)));
        Assert.Equal(SingleKindMessage, error.Message);
    }

    [Fact]
    public async Task Retired_submit_add_on_cannot_be_bought_but_late_payment_is_applied()
    {
        SeedRetiredSubmitsPlan();
        HasActivePlan();
        await Assert.ThrowsAsync<BadRequestException>(() => BuyAsync(SubmitsPlanId, 1));
        var transaction = SeedTransaction(SubmitsPlanId);

        await _sut.HandleWebhookAsync(
            "ok", new SePayWebhookPayloadDto { Content = transaction.TransactionCode, TransferAmount = transaction.Amount });

        Assert.Equal(PaymentStatus.Paid, transaction.Status);
        VerifyPlanApplied(transaction, Times.Once());
    }
}
