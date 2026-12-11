async function runGuideCommand(command, args) {
    if (location.origin !== "https://game.skland.com") throw Error("请先完成官网登录。");
    const bridge = window.__hongxueSklandBridge ??= {};
    function safeFind(obj, test) {
        return Object.values(obj).find(v => {
            // Some official exports are proxies that reject unknown properties.
            try { return Boolean(test(v)); }
            catch { return false; }
        });
    }
    // Use the same guide client already loaded by the official page. Its browser profile owns authentication.
    const assets = () => performance.getEntriesByType("resource")
        .filter(entry => /^https:\/\/assets\.skland\.com\/_static_assets\/game-tools(?:-[\w-]+)?\//.test(entry.name))
        .map(entry => new URL(entry.name));
    const account = await (bridge.account ??= (async () => {
        for (let i = 0; i < 180; i++) {
            const entry = assets().find(url => /\/entry_index-[\w-]+\.js$/.test(url.pathname));
            if (entry) {
                bridge.entry = await import(entry.href);
                bridge.entryUrl = entry.href;
                const account = safeFind(bridge.entry, v =>
                    typeof v?.ready === "function" && typeof v.login === "function" && "isLogin" in v);
                if (!account) throw Error("官网登录组件已更新。");
                return account;
            }
            await new Promise(resolve => setTimeout(resolve, 80));
        }
        throw Error("官网攻略模块未加载，请重新连接。");
    })().catch(error => { delete bridge.account; throw error; }));
    await account.ready();
    if (command === "login") {
        if (!account.isLogin) await account.login();
        return true;
    }
    if (!navigator.onLine) throw Error("网络未连接。");
    const user = account.isLogin && (await account.userInfo)?.user;
    if (account.isLogin !== false && user?.id == null) throw Error("暂时无法读取森空岛账号。");
    if (command === "account") return user ? { id: String(user.id), name: user.nickname, avatar: typeof user.avatar === "string" ? user.avatar : user.avatar?.url } : null;
    if (!user || String(user.id) !== args.accountId)
        throw Object.assign(Error("当前账号已变化，请重新连接森空岛。"), { name: "GuideAccountChanged" });
    if (command === "history-editor") {
        for (let attempt = 0; attempt < 100; attempt++) {
            const trigger = Array.from(document.querySelectorAll("button, [role=button], a, [tabindex], div, span")).find(
                element => element.childElementCount === 0 && element.textContent.trim() === "导入历史战绩"
                    && element.getClientRects().length && !element.closest("button:disabled, [aria-disabled=true]"));
            if (trigger) {
                trigger.click();
                return true;
            }
            await new Promise(resolve => setTimeout(resolve, 100));
        }
        throw Error("官网编辑页未提供「导入历史战绩」，请核对角色绑定与官网权限。");
    }
    const client = await (bridge.client ??= (async () => {
        for (const url of assets().filter(url => /\/dist-[\w-]+\.js$/.test(url.pathname))) {
            const module = await import(url.href);
            const client = safeFind(module, value => typeof value?.getMyCollectedList === "function");
            if (client) return client;
        }
        throw Error("官网攻略组件已更新或尚未加载。");
    })().catch(error => { delete bridge.client; throw error; }));
    if (command === "history-role") {
        const findPlayer = () => safeFind(bridge.entry, v =>
            typeof v === "function" && typeof v.prototype?.getGameRole === "function");
        let GamePlayer = findPlayer();
        if (!GamePlayer) {
            // Rolldown leaves the class binding undefined until its own initializer runs.
            // Resolve that export from the same module without invoking unrelated functions.
            const response = await fetch(bridge.entryUrl, { credentials: "omit" });
            if (!response.ok) throw Error("官网角色组件加载失败，请重新连接。");
            const exports = (await response.text()).matchAll(/\bexport\s*\{([^{}]*)\}/g);
            for (const [, names] of exports) {
                const alias = names.match(/(?:^|,)\s*init_GamePlayer(?:\s+as\s+([\w$]+))?\s*(?:,|$)/);
                if (!alias) continue;
                const initialize = bridge.entry[alias[1] ?? "init_GamePlayer"];
                if (typeof initialize === "function") initialize();
                break;
            }
            GamePlayer = findPlayer();
        }
        if (!GamePlayer || typeof client.setGameRole !== "function")
            throw Error("官网角色组件已更新，暂时无法同步战绩。");
        const player = new GamePlayer({});
        await new Promise(resolve => player.ready(resolve));
        const role = await player.getGameRole("ak");
        if (!account.isLogin || String((await account.userInfo)?.user?.id) !== args.accountId)
            throw Object.assign(Error("当前账号已变化，请重新同步。"), { name: "GuideAccountChanged" });
        if (role?.code !== 0) throw Error("森空岛暂未能读取游戏角色，请稍后重试。");
        if (!role.data?.uid) throw Error("森空岛未返回已绑定的明日方舟角色，请核对当前账号。");
        client.setGameRole(role.data.uid);
        return true;
    }
    if (command === "history") {
        if (typeof client.fetchGameHistoryRecord !== "function") return false;
        await client.getStaticInfo();
        const result = await client.fetchGameHistoryRecord();
        // Preserve a direct rejection for the host's role refresh and diagnostic.
        if (typeof result?.code === "number" && result.code !== 0) return { code: result.code };
        // A decoded list needs the original network response.
        return typeof result?.code === "number" ? result : true;
    }
    if (command === "history-resources") {
        const results = await Promise.allSettled(args.versions.map(async version => {
            const scope = version.seasonId && version.versionId
                ? { seasonId: version.seasonId, versionId: version.versionId } : undefined;
            const info = await client.getStaticInfo(scope);
            const named = (ids, lookup) => Object.fromEntries(ids.map(id => [id, lookup(id)?.name])
                .filter(([, name]) => typeof name === "string" && name.length));
            const operators = version.charIds.map(id => info.operatorMap[id]).filter(Boolean);
            const skills = new Map(operators.flatMap(op => op.skills.map(skill => [skill.id, skill])));
            const modules = new Map(operators.flatMap(op => op.modules.map(module => [module.id, module])));
            const bonds = new Map(Object.entries(info.factionMap).map(([id, bond]) => [id.replace(/Ship$/i, ""), bond]));
            return {
                key: version.key,
                names: {
                    Operators: named(version.charIds, id => info.operatorMap[id]),
                    Equipment: named(version.equipIds, id => info.equipMap[id]),
                    Covenants: named(version.bondIds, id => bonds.get(id)),
                    Skills: named(version.skillIds, id => skills.get(id)),
                    Modules: named(version.moduleIds, id => modules.get(id))
                }
            };
        }));
        return Object.fromEntries(results.filter(result => result.status === "fulfilled").map(({ value }) => [value.key, value.names]));
    }
    if (command === "list") {
        const seasonId = args.season || await (bridge.latestSeasonId ??= client.getStaticInfo()
            .then(info => info.latestSeasonId).catch(error => { delete bridge.latestSeasonId; throw error; }));
        const query = { seasonId, pageSize: 10, pageToken: args.cursor || "", sortType: args.sortType ?? 1 };
        if (args.titleKeyword) query.titleKeyword = args.titleKeyword;
        if (args.seasonBondId) query.seasonBondId = args.seasonBondId;
        if (args.regularBondIds.length) query.regularBondIds = args.regularBondIds;
        if (args.strategyId) query.strategyId = args.strategyId;
        const page = args.section === "collected" ? await client.getMyCollectedList(query)
            : args.section === "published" ? await client.getMyGuideList(query) : await client.getGuideList(query);
        // Both browsing paths feed the same catalogue and lineup importer.
        const mapValues = (map, convert) => Object.fromEntries(Object.entries(map).map(([id, value]) => [id, convert(value)]));
        const seasonResourceMap = mapValues(page.seasonResourceMap, season => ({
            versionResourceMap: mapValues(season.versionResourceMap, version => ({
                chars: mapValues(version.operatorMap, op => ({ ...op, shopLevel: op.tier,
                    skills: op.skills.map(s => ({...s, skillId: s.id})),
                    modules: op.modules.map(m => ({...m, moduleId: m.id})) })),
                items: mapValues(version.equipMap, item => ({...item, effectDesc: item.description})),
                strategies: version.strategyMap, bonds: version.factionMap, richText: version.richTextDataMap
            }))
        }));
        const list = page.list.filter(item => !item.isInvalid).map(({guide, relation, stats, season, poster}) => ({
            invalid: 0, rel: relation, rts: stats, seasonTag: season, poster,
            guide: {...guide, guideId: guide.id, publishAtTs: Math.floor(guide.publishAt / 1000),
                tabs: guide.tabs.map(tab => ({
                    tabType: tab.type === "FORMATION" ? 1 : tab.type === "ROUND" ? 2 : 0,
                    startRound: tab.startRound, endRound: tab.endRound, operationIdea: tab.description,
                    activeBonds: tab.activeFactions ? {seasonBondIds: tab.activeFactions.coreFactionIds, regularBondIds: tab.activeFactions.additionalFactionIds} : null,
                    recChars: tab.operators.map(op => ({charId: op.operatorId, mergeLevel: op.eliteLevel, skillId: op.skillId, moduleId: op.moduleId})),
                    recItems: tab.equips.map(eq => ({itemId: eq.equipId}))
                }))}
        }));
        return {list, seasonResourceMap, pageToken: page.pageToken, hasMore: page.hasMore};
    }
    if (command === "reaction") {
        const result = args.kind === "collected"
            ? await (args.active ? client.collectGuide(args.id) : client.cancelCollectGuide(args.id))
            : await (args.active ? client.likeGuide(args.id) : client.cancelLikeGuide(args.id));
        if (result.code !== 0) throw Error(result.message || "官网未接受该操作。");
        return true;
    }
    if (command === "prepare" || command === "publish") {
        const access = await client.canCreateGuide();
        if (!access.canCreate) throw Error(access.reason || "此账号暂无发布资格，请核对绑定角色和攻略站发布规则。");
        const info = await client.getStaticInfo();
        const idFor = (map, name) => {
            const matches = Object.values(map).filter(value => value.name === name);
            if (matches.length !== 1) throw Error("无法对应当前赛季资源：" + name);
            return matches[0].id;
        };
        const tabs = args.draft.tabs.map(stage => ({
            type: stage.final ? "FORMATION" : "ROUND", startRound: stage.start || 0, endRound: stage.end || 0,
            operators: stage.operators.map(op => ({ operatorId: idFor(info.operatorMap, op.name), eliteLevel: op.elite ? 1 : 0,
                skillId: op.skill, moduleId: op.module })),
            equips: stage.gear.map(name => ({ equipId: idFor(info.equipMap, name) })), description: stage.notes
        }));
        for (const id of args.draft.strategyIds)
            if (!info.strategyMap[id]) throw Error("此策略不属于当前赛季：" + id);
        if (command === "prepare") return tabs.map(tab => client.calculateActiveFactions(
            tab.operators.map(op => ({ id: op.operatorId, eliteLevel: op.eliteLevel })), undefined, true)
            .map(faction => info.factionMap[faction.id].name));
        const result = await client.createGuide({ title: args.draft.title, applicableScope: args.draft.scope,
            strategyIds: args.draft.strategyIds, tabs });
        return { guideId: String(result.guideId || "") };
    }
    throw Error("不支持的攻略操作。");
}
