using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.Tests.Data;

public class EnemyCatalogTests
{
    [Fact]
    public void EveryRouteNameHasLocalDetailsAndEveryNormalVariantResolvesById()
    {
        var catalog = EnemyCatalog.Default;
        foreach (var (id, name, _) in CaptureContract.Enemies)
        {
            if (name == null) continue;
            if (CaptureContract.Bosses.Any(b => b.Name == name))
            {
                Assert.Equal(name, catalog.FindBoss(name)?.Name);
                continue;
            }
            var profile = Assert.IsType<EnemyProfile>(catalog.Find(id));
            Assert.Equal(name, profile.Name);
            Assert.Equal(name, catalog.Find(name)?.Name);
            Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "data", profile.IconPath)));
            Assert.Equal(8, profile.Stats.Length);
        }
        var dog = catalog.Find("猎狗pro")!;
        Assert.Equal((1700, 260, 1.9, "近战"), (dog.MaxHp, dog.Atk, dog.MoveSpeed, dog.AttackType));
        Assert.Equal("特异", catalog.Find("enemy_1010_demon_2")!.Training);
        Assert.Null(catalog.Find("未收录"));
    }
}
