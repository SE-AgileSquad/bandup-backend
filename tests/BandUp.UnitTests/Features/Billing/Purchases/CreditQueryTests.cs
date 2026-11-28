using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Billing.Purchases;
using BandUp.Application.Features.Billing.Purchases.GetCreditBalance;
using BandUp.Application.Features.Billing.Purchases.ListCreditTransactions;
using BandUp.Application.Features.Identity;
using NSubstitute;
using Shouldly;

namespace BandUp.UnitTests.Features.Billing.Purchases;

public sealed class CreditQueryTests
{
    private readonly Guid _userId = Guid.NewGuid();
    private readonly ICurrentUser _current = Substitute.For<ICurrentUser>();
    private readonly IUserRepository _users = Substitute.For<IUserRepository>();
    private readonly ICreditQueries _credits = Substitute.For<ICreditQueries>();

    public CreditQueryTests()
    {
        _current.IsAuthenticated.Returns(true);
        _current.UserId.Returns(_userId);
        _users.IsActiveAsync(_userId, Arg.Any<CancellationToken>()).Returns(true);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(13)]
    public async Task BILL_06_Balance_Uses_The_Signed_In_Owner_And_Preserves_A_Real_Zero(int balance)
    {
        _credits.GetBalanceAsync(_userId, Arg.Any<CancellationToken>()).Returns(balance);
        var result = await Balance().HandleAsync(new(), CancellationToken.None);
        result.Value.Balance.ShouldBe(balance);
        await _credits.Received(1).GetBalanceAsync(_userId, CancellationToken.None);
    }

    [Fact]
    public async Task BILL_06_Missing_Accounts_Are_Conflicts_For_Both_Reads()
    {
        _credits.GetBalanceAsync(_userId, Arg.Any<CancellationToken>()).Returns((int?)null);
        (await Balance().HandleAsync(new(), CancellationToken.None)).Error!.Code.ShouldBe("CREDIT_ACCOUNT_NOT_FOUND");
        (await History().HandleAsync(new(new()), CancellationToken.None)).Error!.Code.ShouldBe("CREDIT_ACCOUNT_NOT_FOUND");
        await _credits.DidNotReceive().ListTransactionsAsync(Arg.Any<Guid>(), Arg.Any<PageRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("anonymous", ErrorType.Unauthorized)]
    [InlineData("missing-id", ErrorType.Unauthorized)]
    [InlineData("empty-id", ErrorType.Unauthorized)]
    [InlineData("inactive", ErrorType.Forbidden)]
    public async Task BILL_06_Access_Is_Checked_Before_Reading_Any_Credit_Data(string scenario, ErrorType expected)
    {
        switch (scenario)
        {
            case "anonymous": _current.IsAuthenticated.Returns(false); break;
            case "missing-id": _current.UserId.Returns((Guid?)null); break;
            case "empty-id": _current.UserId.Returns(Guid.Empty); break;
            default: _users.IsActiveAsync(_userId, Arg.Any<CancellationToken>()).Returns(false); break;
        }
        (await Balance().HandleAsync(new(), CancellationToken.None)).Error!.Type.ShouldBe(expected);
        (await History().HandleAsync(new(new()), CancellationToken.None)).Error!.Type.ShouldBe(expected);
        await _credits.DidNotReceive().GetBalanceAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _credits.DidNotReceive().ListTransactionsAsync(Arg.Any<Guid>(), Arg.Any<PageRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BILL_06_History_Uses_The_Server_Owner_And_Standard_Page_Contract()
    {
        _credits.GetBalanceAsync(_userId, Arg.Any<CancellationToken>()).Returns(3);
        PageRequest page = new(2, 5);
        PagedResult<CreditTransactionDto> expected = PagedResult<CreditTransactionDto>.Create([], page, 3);
        _credits.ListTransactionsAsync(_userId, page, Arg.Any<CancellationToken>()).Returns(expected);
        var result = await History().HandleAsync(new(page), CancellationToken.None);
        result.Value.ShouldBe(expected);
        await _credits.Received(1).ListTransactionsAsync(_userId, page, CancellationToken.None);
    }

    private GetCreditBalanceHandler Balance() => new(new(_current, _users), _credits);
    private ListCreditTransactionsHandler History() => new(new(_current, _users), _credits);
}
