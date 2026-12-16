using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EquipmentCheckout.Data;

public sealed record Checkout(int Id, string Equipment, string Borrower, int Quantity, bool Returned)
{
    public string Status => Returned ? "Returned" : "On loan";
    public string QuantityLabel => Quantity == 1 ? "1 unit" : $"{Quantity} units";
}

internal sealed class CheckoutEntity
{
    public int Id { get; set; }
    public string Equipment { get; set; } = "";
    public string Borrower { get; set; } = "";
    public int Quantity { get; set; }
    public bool Returned { get; set; }
}

internal sealed class CheckoutDb(DbContextOptions<CheckoutDb> options) : DbContext(options)
{
    internal DbSet<CheckoutEntity> Checkouts => Set<CheckoutEntity>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        var checkout = model.Entity<CheckoutEntity>();
        checkout.ToTable("equipment_checkouts");
        checkout.Property(row => row.Equipment).HasMaxLength(100).IsRequired();
        checkout.Property(row => row.Borrower).HasMaxLength(100).IsRequired();
    }
}

internal sealed class CheckoutRepository(DbContextOptions<CheckoutDb> options)
{
    internal static CheckoutRepository ForMySql(string connectionString) =>
        new(new DbContextOptionsBuilder<CheckoutDb>().UseMySQL(connectionString).Options);

    internal static CheckoutRepository ForSqlite(string databasePath)
    {
        var path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var connection = new SqliteConnectionStringBuilder { DataSource = path };
        return new CheckoutRepository(new DbContextOptionsBuilder<CheckoutDb>()
            .UseSqlite(connection.ConnectionString).Options);
    }

    private CheckoutDb Connect() => new(options);

    internal async Task InitializeAsync()
    {
        await using var db = Connect();
        if (!await db.Database.EnsureCreatedAsync().ConfigureAwait(false))
            return;

        db.Checkouts.AddRange(
            new CheckoutEntity { Equipment = "Thermal camera", Borrower = "Morgan Lee", Quantity = 2 },
            new CheckoutEntity { Equipment = "Laser distance meter", Borrower = "Sam Patel", Quantity = 1 },
            new CheckoutEntity { Equipment = "Tripod kit", Borrower = "Alex Rivera", Quantity = 3 },
            new CheckoutEntity { Equipment = "Acoustic calibrator", Borrower = "Jamie Chen", Quantity = 1, Returned = true });
        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    internal async Task<List<Checkout>> ListAsync()
    {
        await using var db = Connect();
        return await db.Checkouts.AsNoTracking().OrderBy(row => row.Id)
            .Select(row => new Checkout(row.Id, row.Equipment, row.Borrower, row.Quantity, row.Returned))
            .ToListAsync().ConfigureAwait(false);
    }

#if CHECKOUT_FORMS_26
    internal async Task<Checkout?> FindAsync(int id, CancellationToken token)
    {
        await using var db = Connect();
        return await db.Checkouts.AsNoTracking().Where(row => row.Id == id)
            .Select(row => new Checkout(row.Id, row.Equipment, row.Borrower, row.Quantity, row.Returned))
            .SingleOrDefaultAsync(token).ConfigureAwait(false);
    }
#endif

    internal async Task<int> SaveAsync(Checkout draft)
    {
        await using var db = Connect();
        var row = draft.Id == 0
            ? new CheckoutEntity()
            : await db.Checkouts.FindAsync(draft.Id).ConfigureAwait(false)
                ?? throw new InvalidOperationException("This checkout was removed. Reload the list.");
        row.Equipment = draft.Equipment;
        row.Borrower = draft.Borrower;
        row.Quantity = draft.Quantity;
        row.Returned = draft.Returned;
        if (draft.Id == 0)
            db.Checkouts.Add(row);
        await db.SaveChangesAsync().ConfigureAwait(false);
        return row.Id;
    }

    internal async Task RemoveAsync(int id)
    {
        await using var db = Connect();
        var row = await db.Checkouts.FindAsync(id).ConfigureAwait(false);
        if (row is null)
            return;

        db.Checkouts.Remove(row);
        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    internal async Task<string> DatabaseVersionAsync()
    {
        await using var db = Connect();
        await db.Database.OpenConnectionAsync().ConfigureAwait(false);
        var provider = db.Database.IsSqlite() ? "SQLite" : "MySQL";
        return $"{provider} {db.Database.GetDbConnection().ServerVersion}";
    }
}
