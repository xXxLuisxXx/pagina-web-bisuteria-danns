using System.Linq.Expressions;
using Bisuteria.Domain.Common;

namespace Bisuteria.Application.Interfaces;

/// <summary>
/// Contrato genérico de acceso a datos.
/// </summary>
public interface IRepository<T> where T : BaseEntity
{
    /// <summary>Permite separar consultas con varias colecciones sin acoplar Application al proveedor relacional.</summary>
    IQueryable<T> Query(bool splitQuery = false);

    Task<T?> GetByIdAsync(int id, CancellationToken cancellationToken = default);

    Task<T?> FirstOrDefaultAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default);

    Task<List<T>> ListAsync(CancellationToken cancellationToken = default);

    Task<List<T>> ListAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default);

    Task<bool> AnyAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default);

    Task<int> CountAsync(Expression<Func<T, bool>>? predicate = null, CancellationToken cancellationToken = default);

    Task AddAsync(T entity, CancellationToken cancellationToken = default);

    void Update(T entity);

    void Remove(T entity);

    void RemoveRange(IEnumerable<T> entities);
}
