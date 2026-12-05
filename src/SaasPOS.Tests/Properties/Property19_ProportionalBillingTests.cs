using FsCheck;
using FsCheck.Xunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using SaasPOS.Application.Interfaces;
using SaasPOS.Infrastructure.Data;
using SaasPOS.Infrastructure.Services;

namespace SaasPOS.Tests.Properties;

/// <summary>
/// Property-based tests for proportional billing formula correctness.
/// **Validates: Requirements 19.2**
///
/// Property 19: Proportional billing formula correctness.
/// For any valid monthly fee (CuotaMensual) > 0 and any contract date:
/// 1. When contracted on day 3 → cuota == mensualidad (full charge)
/// 2. When contracted on any other day → cuota == Math.Round((mensualidad / daysInMonth) * daysUntilNextDay3, 2)
/// 3. Cuota is always > 0 and &lt;= mensualidad
/// </summary>
public class Property19_ProportionalBillingTests
{
    private readonly BillingService _service;

    public Property19_ProportionalBillingTests()
    {
        // CalcularCuotaProporcional is a pure method that doesn't use any dependencies,
        // so we provide mocked/dummy dependencies to satisfy the constructor.
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"PropBilling_{Guid.NewGuid()}")
            .Options;
        var tenantContext = new Mock<ITenantContext>();
        tenantContext.Setup(t => t.ComercioId).Returns(1);
        var db = new AppDbContext(options, tenantContext.Object);

        var auditService = new Mock<IAuditService>();
        var notificationService = new Mock<INotificationService>();
        var emailService = new Mock<IEmailService>();
        var jtiBlocklist = new Mock<IJtiBlocklist>();
        var logger = new Mock<ILogger<BillingService>>();

        _service = new BillingService(
            db,
            auditService.Object,
            notificationService.Object,
            emailService.Object,
            jtiBlocklist.Object,
            logger.Object);
    }

    /// <summary>
    /// Generates a positive decimal monthly fee in a reasonable range (0.01 to 9999.99).
    /// </summary>
    private static Gen<decimal> GenPositiveFee() =>
        Gen.Choose(1, 999999)
           .Select(i => (decimal)i / 100m);

    /// <summary>
    /// Generates a valid year between 2020 and 2030.
    /// </summary>
    private static Gen<int> GenYear() =>
        Gen.Choose(2020, 2030);

    /// <summary>
    /// Generates a valid month (1 to 12).
    /// </summary>
    private static Gen<int> GenMonth() =>
        Gen.Choose(1, 12);

    /// <summary>
    /// Generates a valid day for a given year/month, excluding day 3.
    /// </summary>
    private static Gen<int> GenDayNotThree(int year, int month)
    {
        var daysInMonth = DateTime.DaysInMonth(year, month);
        // Generate days 1-daysInMonth excluding 3
        return Gen.Choose(1, daysInMonth - 1)
                  .Select(d => d >= 3 ? d + 1 : d);
    }

    /// <summary>
    /// For any mensualidad > 0 and any year/month, contracting on day 3 always returns full price.
    /// **Validates: Requirements 19.2**
    /// </summary>
    [Property(MaxTest = 100)]
    public Property Day3_AlwaysReturnsFullPrice()
    {
        var gen =
            from precio in GenPositiveFee()
            from year in GenYear()
            from month in GenMonth()
            select (precio, year, month);

        return Prop.ForAll(gen.ToArbitrary(), tuple =>
        {
            var (mensualidad, year, month) = tuple;
            var fecha = new DateTime(year, month, 3);

            var result = _service.CalcularCuotaProporcional(mensualidad, fecha);

            return (result == mensualidad)
                .Label($"Expected full price {mensualidad} on day 3, got {result} (date={fecha:yyyy-MM-dd})");
        });
    }

    /// <summary>
    /// For any date NOT on day 3, the result equals the manual formula:
    /// Math.Round((mensualidad / daysInMonth) * daysUntilNextDay3, 2)
    /// **Validates: Requirements 19.2**
    /// </summary>
    [Property(MaxTest = 100)]
    public Property NonDay3_CalculatesCorrectProportional()
    {
        var gen =
            from precio in GenPositiveFee()
            from year in GenYear()
            from month in GenMonth()
            from day in GenDayNotThree(year, month)
            select (precio, year, month, day);

        return Prop.ForAll(gen.ToArbitrary(), tuple =>
        {
            var (mensualidad, year, month, day) = tuple;
            var fecha = new DateTime(year, month, day);

            // Manually compute expected result using the formula from Req 19.2
            DateTime proximoDia3;
            if (fecha.Day < 3)
            {
                proximoDia3 = new DateTime(fecha.Year, fecha.Month, 3);
            }
            else
            {
                var nextMonth = fecha.AddMonths(1);
                proximoDia3 = new DateTime(nextMonth.Year, nextMonth.Month, 3);
            }

            var diasTotalesMes = DateTime.DaysInMonth(fecha.Year, fecha.Month);
            var diasRestantes = (proximoDia3 - fecha).Days;
            var expected = Math.Round((mensualidad / diasTotalesMes) * diasRestantes, 2);

            var result = _service.CalcularCuotaProporcional(mensualidad, fecha);

            return (result == expected)
                .Label($"Expected {expected}, got {result} (price={mensualidad}, date={fecha:yyyy-MM-dd}, daysInMonth={diasTotalesMes}, daysRemaining={diasRestantes})");
        });
    }

    /// <summary>
    /// For any valid monthly fee (CuotaMensual) > 0 and any valid date, the cuota is always > 0 and &lt;= mensualidad.
    /// **Validates: Requirements 19.2**
    /// </summary>
    [Property(MaxTest = 100)]
    public Property Result_AlwaysPositiveAndBounded()
    {
        var gen =
            from precio in GenPositiveFee()
            from year in GenYear()
            from month in GenMonth()
            from day in Gen.Choose(1, DateTime.DaysInMonth(year, month))
            select (precio, year, month, day);

        return Prop.ForAll(gen.ToArbitrary(), tuple =>
        {
            var (mensualidad, year, month, day) = tuple;
            var fecha = new DateTime(year, month, day);

            var result = _service.CalcularCuotaProporcional(mensualidad, fecha);

            return (result > 0m && result <= mensualidad)
                .Label($"Expected 0 < cuota <= {mensualidad}, got {result} (date={fecha:yyyy-MM-dd})");
        });
    }

    /// <summary>
    /// La hora del día no altera la cuota: se calcula sobre la fecha (no se pierde un día).
    /// </summary>
    [Property(MaxTest = 100)]
    public Property Result_IsIndependentOfTimeOfDay()
    {
        var gen =
            from fee in GenPositiveFee()
            from year in GenYear()
            from month in GenMonth()
            from day in Gen.Choose(1, DateTime.DaysInMonth(year, month))
            from segundos in Gen.Choose(0, 86399)
            select (fee, year, month, day, segundos);

        return Prop.ForAll(gen.ToArbitrary(), tuple =>
        {
            var (fee, year, month, day, segundos) = tuple;
            var fecha = new DateTime(year, month, day);

            var sinHora = _service.CalcularCuotaProporcional(fee, fecha);
            var conHora = _service.CalcularCuotaProporcional(fee, fecha.AddSeconds(segundos));

            return (sinHora == conHora)
                .Label($"Sin hora {sinHora} vs con hora {conHora} (date={fecha:yyyy-MM-dd}, +{segundos}s)");
        });
    }
}
