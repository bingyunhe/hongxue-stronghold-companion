// Usage: node tools/build_placement_samples.mjs <Stronghold-Protocol checkout> --version act3autochess@V3_1_1
// Reference simulator from CarlosDJY/garrison-rl 06d6bf9, Stardust-minus/Stronghold-Protocol 8c3c6696019b.
import { readFileSync, writeFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const [, , checkout, flag, version] = process.argv;
if (!checkout || flag !== '--version' || version !== 'act3autochess@V3_1_1') {
    throw new Error('Expected a Stronghold-Protocol checkout and --version act3autochess@V3_1_1');
}
const moduleUrl = path => pathToFileURL(resolve(checkout, path)).href;
await import(moduleUrl('tools/versions/runtime.mjs'));
const { Match } = await import(moduleUrl('server/match/Match.js'));
const { VirtualScheduler } = await import(moduleUrl('server/match/scheduler.js'));
const { getData } = await import(moduleUrl('server/data.js'));
const { buildNormalWave } = await import(moduleUrl('server/match/waves.js'));
const { KITTED_CHARS } = await import(moduleUrl('server/sim/content/kits/index.js'));
const { diySlot, diySlotIds } = await import(moduleUrl('shared/diy.js'));
const { checkDiyPicks } = await import(moduleUrl('shared/protocol.js'));
const data = getData();
const profiles = JSON.parse(readFileSync(new URL('../data/operator_profiles.json', import.meta.url), 'utf8')).operators;
const custom = JSON.parse(readFileSync(new URL('../data/custom_operators.json', import.meta.url), 'utf8')).operators;
const scenarios = [[5, 89, '9,6'], [8, 311, '10,7'], [9, 619, '9,7'], [11, 947, '10,6']];

function meanDamage(id, picks) {
    let total = 0;
    for (const [round, seed, cell] of scenarios) {
        const match = new Match({
            roomCode: 'CALIB', mode: 'solo', difficulty: '规程等级8', modeId: 'mode_single_8',
            seats: [{ seat: 0, playerId: 'p', name: 'p', isBot: true, connected: true }],
            seed, data, scheduler: new VirtualScheduler(), send() {}, broadcast() {}, onEnd() {},
            log: { warn() {}, info() {}, debug() {}, error(message) { throw Error(String(message)); } },
        });
        match.round = round;
        match.stageId = 'act3autochess_m03';
        match.stage = data.stages[match.stageId];
        match.wave = buildNormalWave(match.gd, match.rngWaves, match.factions, round);
        const player = match.players.get('p');
        if (picks && (!player.setDiy(picks, { allowBot: true }) || !player.diyPickOf(id))) {
            throw Error(`Failed to populate DIY slot ${id}`);
        }
        const piece = player.newPiece('chess', id);
        piece.dir = 'RIGHT';
        player.board.set(cell, piece);
        player.recompute();
        match.dispatch(player, 'onPrepEnd', { round });
        const options = match._normalOpts(player, { preview: true });
        if (!options.spawns.length || options.players[0].units.length !== 1 || !match.deployMapFor(player).has(cell)) {
            throw Error(`Invalid calibration battle for ${id}, round ${round}`);
        }
        const battle = match.newBattle(options, { preview: true });
        if (picks && !battle.units.some(u => u.defId === id && u.name === player.gd.chess(id).name)) {
            throw Error(`Missing DIY operator in battle for ${id}`);
        }
        while (!battle.finished) battle.step();
        total += battle.result().perPlayer.p.damageDealt;
    }
    return Math.round(total / scenarios.length);
}

const entries = Object.values(data.chess)
    .filter(piece => piece.visible && !piece.isGolden && Object.hasOwn(profiles, piece.name))
    .map(piece => ({ name: piece.name, normal: meanDamage(piece.chessId), elite: meanDamage(piece.goldenId) }));
if (!entries.length) throw Error('No operator profiles matched the simulator');
const regularCount = entries.length;
const slots = diySlotIds(data).map(id => diySlot(id, data));
for (const { name, sourceCharId: charId, tier } of custom) {
    if (!KITTED_CHARS.includes(charId)) continue;
    const { baseId, goldenId } = slots.find(slot => slot.tier === tier);
    // One reference build per name: highest available skill index, no module.
    const picks = [2, 1, 0].map(skillIndex => ({ [baseId]: { charId, skillIndex, uniEquipId: null } }))
        .find(p => checkDiyPicks(p, { data, kitted: KITTED_CHARS }).picks?.[baseId]);
    if (!picks) throw Error(`No valid DIY loadout for ${name}`);
    entries.push({ name, normal: meanDamage(baseId, picks), elite: meanDamage(goldenId, picks) });
}
entries.sort((a, b) => a.name < b.name ? -1 : a.name > b.name ? 1 : 0);
if (new Set(entries.map(row => row.name)).size !== entries.length) throw Error('Duplicate operator name');
console.log(`${regularCount} regular, ${entries.length - regularCount}/${custom.length} custom`);
writeFileSync(new URL('../data/placement_damage_samples.json', import.meta.url), JSON.stringify(entries, null, 2) + '\n');
