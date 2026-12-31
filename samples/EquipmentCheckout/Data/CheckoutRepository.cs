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
        checkout.Property(row => row.Equipment).HasMaxLength(100).IsRequired().IsConcurrencyToken();
        checkout.Property(row => row.Borrower).HasMaxLength(100).IsRequired().IsConcurrencyToken();
        checkout.Property(row => row.Quantity).IsConcurrencyToken();
        checkout.Property(row => row.Returned).IsConcurrencyToken();
    }
}

internal sealed class CheckoutRepository(DbContextOptions<CheckoutDb> options)
{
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

    internal async Task<List<Checkout>> ListAsync(CancellationToken token = default)
    {
        await using var db = Connect();
        return await db.Checkouts.AsNoTracking().OrderBy(row => row.Id)
            .Select(row => new Checkout(row.Id, row.Equipment, row.Borrower, row.Quantity, row.Returned))
            .ToListAsync(token).ConfigureAwait(false);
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

    internal async Task<int> SaveAsync(Checkout draft, Checkout? original = null)
    {
        await using var db = Connect();
        var row = draft.Id == 0 || original != null
            ? new CheckoutEntity { Id = draft.Id }
            : await db.Checkouts.FindAsync(draft.Id).ConfigureAwait(false)
                ?? throw new InvalidOperationException("This checkout was removed. Reload the list.");
        row.Equipment = draft.Equipment;
        row.Borrower = draft.Borrower;
        row.Quantity = draft.Quantity;
        row.Returned = draft.Returned;
        if (draft.Id == 0)
            db.Checkouts.Add(row);
        else if (original != null)
        {
            // Compare the row the user edited in the UPDATE itself, including a
            // normalized edit that would otherwise issue no SQL.
            db.Checkouts.Update(row).OriginalValues.SetValues(original);
        }
        await db.SaveChangesAsync().ConfigureAwait(false);
        return row.Id;
    }

    internal async Task RemoveAsync(Checkout original)
    {
        await using var db = Connect();
        // Use the snapshot the user saw. A fresh read here would accept a
        // competing edit made since the list was loaded.
        var row = new CheckoutEntity { Id = original.Id };
        db.Checkouts.Remove(row).OriginalValues.SetValues(original);
        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    internal async Task<string> DatabaseVersionAsync()
    {
        await using var db = Connect();
        await db.Database.OpenConnectionAsync().ConfigureAwait(false);
        return $"SQLite {db.Database.GetDbConnection().ServerVersion}";
    }
}
