using Give.Offline;
using Monad.Computation;

return Session.Launch(() =>
{
    var path = Path.Combine(AppContext.BaseDirectory, "program.json");
    return new Session(Session.ReadFile(path, EntryPackage.MaxBytes)).Run(args);
});
