using System;

namespace Mercurius.Repo.Repositories
{
    // A save tried to link a row of one business to a row of another (for example a sale line to
    // another business's product id). MercuriusDbContext refuses the whole save; the API answers 400.
    public sealed class CrossTenantReferenceException : InvalidOperationException
    {
        public CrossTenantReferenceException(string entity, string reference)
            : base($"{entity} can't refer to a {reference} from another business.")
        {
        }
    }
}
