import {
  createInitialUserProfile,
  defaultGameSetting,
  formatJstDate,
  type ServerConfig,
  type StoredUserProfile,
  type UserMusicDetail,
} from "./defaults";
import type { KvStore } from "./store";

export interface ApiResult {
  body: Record<string, unknown>;
  bearer?: string;
}

export const ALL_SDEZ_APIS = [
  "Ping",
  "CreateTokenApi",
  "RemoveTokenApi",
  "GetGameSettingApi",
  "GetGameRankingApi",
  "GetGameEventApi",
  "GetGameTournamentInfoApi",
  "GetGameChargeApi",
  "GetGameNgMusicIdApi",
  "GetGameWeeklyDataApi",
  "GetGameMusicScoreApi",
  "GetGameFestaApi",
  "GetPlaceCircleDataApi",
  "GetGameNationalDataApi",
  "GetGameSellingPassPackApi",
  "GetGameKaleidxScopeApi",
  "UpsertClientSettingApi",
  "UpsertClientBookkeepingApi",
  "UpsertClientPlayTimeApi",
  "UpsertClientTestmodeApi",
  "UpsertClientUploadApi",
  "GetUserPreviewApi",
  "UserLoginApi",
  "UserLogoutApi",
  "GetUserDataApi",
  "GetUserCardApi",
  "GetUserCharacterApi",
  "GetUserItemApi",
  "GetUserFavoriteApi",
  "GetUserFavoriteItemApi",
  "GetUserGhostApi",
  "GetUserMapApi",
  "GetUserLoginBonusApi",
  "GetUserRegionApi",
  "GetUserRecommendRateMusicApi",
  "GetUserOptionApi",
  "GetUserExtendApi",
  "GetUserScoreRankingApi",
  "GetUserFriendSeasonRankingApi",
  "GetUserRatingApi",
  "GetUserMusicApi",
  "GetUserCourseApi",
  "GetUserChargeApi",
  "GetUserPortraitApi",
  "GetUserActivityApi",
  "GetUserRivalDataApi",
  "GetUserRivalMusicApi",
  "GetUserMissionDataApi",
  "GetUserFriendBonusApi",
  "GetUserFriendCheckApi",
  "UserFriendRegistApi",
  "GetUserIntimateApi",
  "GetUserShopStockApi",
  "GetUserCircleDataApi",
  "GetUserCirclePointDataApi",
  "GetUserCirclePointRankingApi",
  "GetUserCircleChallengeApi",
  "GetUserFestaApi",
  "GetUserPassApi",
  "GetUserTicketLimitDateApi",
  "GetUserNewItemApi",
  "GetUserNewItemListApi",
  "GetTransferFriendApi",
  "UploadUserPlaylogApi",
  "UpsertUserChargelogApi",
  "UploadUserPhotoApi",
  "UploadUserPortraitApi",
  "UpsertUserAllApi",
  "UpsertUserPassModeApi",
  "UpsertUserPlaceCircleRegistApi",
  "UserPassModeEnterApi",
  "UserPassModeExitApi",
] as const;

const ITEM_KIND_DIVISOR = 10_000_000_000;

interface CardRecord {
  userId: number;
  accessCode: string;
  playerUuid?: string;
  createdAt: string;
}

function randomDigits(length: number): string {
  const bytes = new Uint8Array(length);
  crypto.getRandomValues(bytes);
  let out = "";
  for (let i = 0; i < length; i++) {
    out += String(bytes[i] % 10);
  }
  if (/^0+$/.test(out)) return "1" + out.slice(1);
  return out;
}

function randomHex(bytesLen: number): string {
  const bytes = new Uint8Array(bytesLen);
  crypto.getRandomValues(bytes);
  return Array.from(bytes, (b) => b.toString(16).padStart(2, "0")).join("");
}

function num(val: unknown, fallback = 0): number {
  if (typeof val === "number" && Number.isFinite(val)) return val;
  if (typeof val === "string" && val.trim() !== "") {
    const parsed = Number(val);
    if (Number.isFinite(parsed)) return parsed;
  }
  return fallback;
}

function upsertByKey(
  existing: Record<string, unknown>[],
  incoming: unknown,
  keyFn: (row: Record<string, unknown>) => string,
): Record<string, unknown>[] {
  if (!Array.isArray(incoming) || incoming.length === 0) return existing;
  const map = new Map<string, Record<string, unknown>>();
  for (const row of existing) map.set(keyFn(row), row);
  for (const item of incoming) {
    if (item && typeof item === "object") {
      const rec = item as Record<string, unknown>;
      map.set(keyFn(rec), rec);
    }
  }
  return Array.from(map.values());
}

async function loadProfile(
  store: KvStore,
  userId: number,
  cfg: ServerConfig,
  accessCode = "",
  nickname = "SINMAI",
): Promise<StoredUserProfile> {
  const key = `user_${userId}_profile`;
  const existing = await store.get<StoredUserProfile>(key);
  if (existing) return existing;
  const created = createInitialUserProfile(userId, accessCode || String(userId).padStart(20, "0"), nickname, cfg);
  await store.put(key, created);
  return created;
}

async function loadMusicMap(store: KvStore, userId: number): Promise<Record<string, UserMusicDetail>> {
  return (await store.get<Record<string, UserMusicDetail>>(`user_${userId}_music`)) ?? {};
}

export async function resolveAimeCard(
  store: KvStore,
  cfg: ServerConfig,
  rawAccessCode?: string,
  nickname?: string,
  rawPlayerUuid?: string,
): Promise<{ userId: number; accessCode: string; playerUuid?: string; isNew: boolean }> {
  const cleanUuid = (rawPlayerUuid ?? "").trim();
  if (cleanUuid && /^[A-Za-z0-9_-]{8,64}$/.test(cleanUuid)) {
    const uuidKey = `uuid_${cleanUuid.replace(/-/g, "_")}`;
    const existingByUuid = await store.get<CardRecord>(uuidKey);
    if (existingByUuid) {
      const profile = await loadProfile(store, existingByUuid.userId, cfg, existingByUuid.accessCode, nickname || "SINMAI");
      return {
        userId: existingByUuid.userId,
        accessCode: existingByUuid.accessCode,
        playerUuid: cleanUuid,
        isNew: profile.isNew,
      };
    }
    let accessCode = (rawAccessCode ?? "").replace(/\D/g, "");
    if (accessCode.length !== 20 || /^0+$/.test(accessCode)) {
      accessCode = randomDigits(20);
    }
    const seq = (await store.get<{ nextId: number }>("meta_next_uid")) ?? { nextId: 1000001 };
    const userId = seq.nextId;
    await store.put("meta_next_uid", { nextId: userId + 1 });
    const record: CardRecord = { userId, accessCode, playerUuid: cleanUuid, createdAt: formatJstDate() };
    await store.put(uuidKey, record);
    await store.put(`card_${accessCode}`, record);
    const profile = createInitialUserProfile(userId, accessCode, nickname || "SINMAI", cfg);
    await store.put(`user_${userId}_profile`, profile);
    return { userId, accessCode, playerUuid: cleanUuid, isNew: true };
  }

  let accessCode = (rawAccessCode ?? "").replace(/\D/g, "");
  if (accessCode.length !== 20 || /^0+$/.test(accessCode)) {
    accessCode = randomDigits(20);
  }
  const cardKey = `card_${accessCode}`;
  const existing = await store.get<CardRecord>(cardKey);
  if (existing) {
    const profile = await loadProfile(store, existing.userId, cfg, existing.accessCode, nickname || "SINMAI");
    return { userId: existing.userId, accessCode: existing.accessCode, isNew: profile.isNew };
  }
  const seq = (await store.get<{ nextId: number }>("meta_next_uid")) ?? { nextId: 1000001 };
  const userId = seq.nextId;
  await store.put("meta_next_uid", { nextId: userId + 1 });
  const record: CardRecord = { userId, accessCode, createdAt: formatJstDate() };
  await store.put(cardKey, record);
  const profile = createInitialUserProfile(userId, accessCode, nickname || "SINMAI", cfg);
  await store.put(`user_${userId}_profile`, profile);
  return { userId, accessCode, isNew: true };
}

export async function handleSdezApi(
  apiName: string,
  req: Record<string, unknown>,
  store: KvStore,
  cfg: ServerConfig,
): Promise<ApiResult> {
  const userId = num(req.userId, 0);
  const now = formatJstDate();

  switch (apiName) {
    case "Ping":
      return { body: { result: "1" } };

    case "CreateTokenApi": {
      const bearer = randomHex(24);
      await store.put(`token_${bearer}`, { userId, createdAt: now });
      return { body: { Bearer: bearer }, bearer };
    }

    case "RemoveTokenApi":
      return { body: {} };

    case "GetGameSettingApi":
      return { body: { isAouAccession: false, gameSetting: defaultGameSetting() } };

    case "GetGameEventApi": {
      const type = num(req.type, 1);
      const ids = cfg.eventIds.length > 0 ? cfg.eventIds : [1];
      const gameEventList = ids.map((id) => ({
        type,
        id,
        startDate: "2020-01-01 00:00:00.0",
        endDate: "2099-12-31 23:59:59.0",
      }));
      return { body: { type, gameEventList } };
    }

    case "GetGameRankingApi":
      return { body: { type: num(req.type, 1), gameRankingList: [] } };

    case "GetGameTournamentInfoApi":
      return { body: { length: 0, gameTournamentInfoList: [] } };

    case "GetGameChargeApi":
      return { body: { length: 0, gameChargeList: [], gamePassChargeList: [] } };

    case "GetGameNgMusicIdApi":
      return { body: { length: 0, musicIdList: [], ngMusicDataList: [] } };

    case "GetGameWeeklyDataApi":
      return {
        body: {
          gameWeeklyData: {
            missionCategory: 0,
            updateDate: "2020-01-01 00:00:00",
            beforeDate: "2020-01-01 00:00:00",
          },
        },
      };

    case "GetGameMusicScoreApi":
      return { body: { gameMusicScore: { musicId: 0, level: 0, type: 0, scoreData: "" } } };

    case "GetGameFestaApi":
      return { body: { gameFestaData: null, gameResultFestaData: null } };

    case "GetPlaceCircleDataApi":
      return { body: { returnCode: 1, circleId: 0, aggrDate: "" } };

    case "GetGameNationalDataApi":
      return { body: { nextIndex: 0, nationalDataList: [] } };

    case "GetGameSellingPassPackApi":
      return { body: { gameSellingPassPackList: [] } };

    case "GetGameKaleidxScopeApi":
      return { body: { gameKaleidxScopeList: [] } };

    case "UpsertClientSettingApi":
    case "UpsertClientBookkeepingApi":
    case "UpsertClientPlayTimeApi":
    case "UpsertClientTestmodeApi":
    case "UpsertClientUploadApi":
    case "UpsertUserChargelogApi":
    case "UploadUserPhotoApi":
    case "UploadUserPortraitApi":
    case "UpsertUserPlaceCircleRegistApi":
      return { body: { returnCode: 1, apiName } };

    case "GetUserPreviewApi": {
      const profile = await store.get<StoredUserProfile>(`user_${userId}_profile`);
      if (!profile || profile.isNew) {
        return {
          body: {
            userId,
            userName: "",
            isLogin: false,
            lastGameId: "SDEZ",
            lastDataVersion: cfg.dataVersion,
            lastRomVersion: cfg.romVersion,
            lastLoginDate: "",
            lastPlayDate: "",
            playerRating: 0,
            nameplateId: 1,
            iconId: 1,
            trophyId: 1,
            partnerId: 1,
            frameId: 1,
            dispRate: 0,
            totalAwake: 0,
            isNetMember: 1,
            dailyBonusDate: "2020-01-01 00:00:00",
            headPhoneVolume: 0,
            isInherit: false,
            banState: 0,
          },
        };
      }
      const d = profile.detail;
      return {
        body: {
          userId,
          userName: String(d.userName ?? "SINMAI"),
          isLogin: false,
          lastGameId: String(d.lastGameId ?? "SDEZ"),
          lastDataVersion: String(d.lastDataVersion ?? cfg.dataVersion),
          lastRomVersion: String(d.lastRomVersion ?? cfg.romVersion),
          lastLoginDate: String(d.lastLoginDate ?? profile.lastLoginDate),
          lastPlayDate: String(d.lastPlayDate ?? profile.lastLoginDate),
          playerRating: num(d.playerRating, 0),
          nameplateId: num(d.plateId, 1),
          iconId: num(d.iconId, 1),
          trophyId: num(d.titleId, 1),
          partnerId: num(d.partnerId, 1),
          frameId: num(d.frameId, 1),
          dispRate: num(profile.option.dispRate, 0),
          totalAwake: num(d.totalAwake, 0),
          isNetMember: num(d.isNetMember, 1),
          dailyBonusDate: String(d.dailyBonusDate ?? "2020-01-01 00:00:00"),
          headPhoneVolume: num(profile.option.headPhoneVolume, 0),
          isInherit: false,
          banState: num(d.banState, 0),
        },
      };
    }

    case "UserLoginApi": {
      const accessCode = typeof req.accessCode === "string" ? req.accessCode : "";
      const profile = await loadProfile(store, userId, cfg, accessCode);
      const prevLogin = profile.lastLoginDate || now;
      profile.loginCount += 1;
      profile.consecutiveLoginCount = Math.max(1, profile.consecutiveLoginCount);
      profile.lastLoginDate = now;
      profile.detail.lastLoginDate = now;
      await store.put(`user_${userId}_profile`, profile);
      const bearer = randomHex(24);
      const loginId = Date.now();
      await store.put(`token_${bearer}`, { userId, accessCode: profile.accessCode, loginId, createdAt: now });
      return {
        body: {
          returnCode: 1,
          lastLoginDate: prevLogin,
          loginCount: profile.loginCount,
          consecutiveLoginCount: profile.consecutiveLoginCount,
          loginId,
          Bearer: bearer,
        },
        bearer,
      };
    }

    case "UserLogoutApi":
      return { body: { returnCode: 1 } };

    case "GetUserDataApi": {
      const profile = await loadProfile(store, userId, cfg);
      return { body: { userId, userData: profile.detail, banState: num(profile.detail.banState, 0) } };
    }

    case "GetUserExtendApi": {
      const profile = await loadProfile(store, userId, cfg);
      return { body: { userId, userExtend: profile.extend } };
    }

    case "GetUserOptionApi": {
      const profile = await loadProfile(store, userId, cfg);
      return { body: { userId, userOption: profile.option } };
    }

    case "GetUserRatingApi": {
      const profile = await loadProfile(store, userId, cfg);
      return { body: { userId, userRating: profile.rating } };
    }

    case "GetUserActivityApi": {
      const profile = await loadProfile(store, userId, cfg);
      return { body: { userActivity: profile.activity } };
    }

    case "GetUserMusicApi": {
      const musicMap = await loadMusicMap(store, userId);
      const list = Object.values(musicMap);
      return {
        body: {
          userId,
          nextIndex: 0,
          userMusicList: list.length > 0 ? [{ userMusicDetailList: list }] : [],
        },
      };
    }

    case "GetUserCharacterApi": {
      const profile = await loadProfile(store, userId, cfg);
      return { body: { userId, userCharacterList: profile.characters } };
    }

    case "GetUserMapApi": {
      const profile = await loadProfile(store, userId, cfg);
      return { body: { userId, nextIndex: 0, userMapList: profile.maps } };
    }

    case "GetUserItemApi": {
      const profile = await loadProfile(store, userId, cfg);
      const nextIdx = num(req.nextIndex, 0);
      const itemKind = Math.floor(nextIdx / ITEM_KIND_DIVISOR);
      const filtered = profile.items.filter((item) => num(item.itemKind, -1) === itemKind);
      return { body: { userId, nextIndex: 0, itemKind, userItemList: filtered } };
    }

    case "GetUserFavoriteApi": {
      const profile = await loadProfile(store, userId, cfg);
      const itemKind = num(req.itemKind, 1);
      const found = profile.favorites.find((f) => num(f.itemKind, -1) === itemKind) ?? {
        userId,
        itemKind,
        itemIdList: [],
      };
      return { body: { userId, userFavorite: found } };
    }

    case "GetUserFavoriteItemApi": {
      const profile = await loadProfile(store, userId, cfg);
      const kind = num(req.kind, 1);
      const filtered = profile.favoriteItems.filter((item) => num(item.kind, kind) === kind);
      return { body: { userId, kind, nextIndex: 0, userFavoriteItemList: filtered } };
    }

    case "GetUserCourseApi": {
      const profile = await loadProfile(store, userId, cfg);
      return { body: { userId, nextIndex: 0, userCourseList: profile.courses } };
    }

    case "GetUserChargeApi": {
      const profile = await loadProfile(store, userId, cfg);
      return { body: { userId, length: profile.charges.length, userChargeList: profile.charges } };
    }

    case "GetUserLoginBonusApi": {
      const profile = await loadProfile(store, userId, cfg);
      return { body: { userId, nextIndex: 0, userLoginBonusList: profile.loginBonuses } };
    }

    case "GetUserIntimateApi": {
      const profile = await loadProfile(store, userId, cfg);
      return { body: { userId, length: profile.intimate.length, userIntimateList: profile.intimate } };
    }

    case "GetUserShopStockApi": {
      const profile = await loadProfile(store, userId, cfg);
      return { body: { userId, userShopStockList: profile.shopStock } };
    }

    case "GetUserGhostApi": {
      const profile = await loadProfile(store, userId, cfg);
      return { body: { userId, userGhostList: profile.ghosts } };
    }

    case "GetUserRegionApi": {
      const profile = await loadProfile(store, userId, cfg);
      return { body: { userId, length: profile.regions.length, userRegionList: profile.regions } };
    }

    case "GetUserCardApi":
      return { body: { userId, nextIndex: 0, userCardList: [] } };

    case "GetUserRecommendRateMusicApi":
      return { body: { userId, userRecommendRateMusicIdList: [] } };

    case "GetUserScoreRankingApi":
      return { body: { userId, userScoreRanking: null } };

    case "GetUserFriendSeasonRankingApi":
      return { body: { userId, nextIndex: 0, userFriendSeasonRankingList: [] } };

    case "GetUserPortraitApi":
      return { body: { length: 0, userPortraitList: [] } };

    case "GetUserRivalDataApi":
      return { body: { userId, userRivalData: null } };

    case "GetUserRivalMusicApi":
      return { body: { userId, rivalId: num(req.rivalId, 0), nextIndex: 0, userRivalMusicList: [] } };

    case "GetUserMissionDataApi":
      return {
        body: {
          userId,
          userWeeklyData: {
            lastLoginWeek: "2020-01-01 00:00:00",
            beforeLoginWeek: "2020-01-01 00:00:00",
            friendBonusFlag: false,
          },
          userMissionDataList: [],
        },
      };

    case "GetUserFriendBonusApi":
      return { body: { userId, returnCode: 0, getMiles: 0 } };

    case "GetUserFriendCheckApi":
      return { body: { returnCode: 0 } };

    case "UserFriendRegistApi":
      return { body: { returnCode1: 0, returnCode2: 0 } };

    case "GetUserCircleDataApi":
      return {
        body: {
          circleId: 0,
          circleName: "",
          isPlace: false,
          circleClass: 0,
          lastLoginDate: "",
          circlePointRankingList: [],
          mapBonusId: 0,
          lastMapBonusDate: "",
        },
      };

    case "GetUserCirclePointDataApi":
      return { body: { userId, aggrDate: "", userCirclePointDataList: [] } };

    case "GetUserCirclePointRankingApi":
      return { body: { circleId: 0, circleName: "", aggrDate: "", lastMonthCircleRank: 0, lastMonthPoint: 0 } };

    case "GetUserCircleChallengeApi":
      return { body: { userId, userCircleChallenge: null, circleCircleChallenge: null, achievement: 0 } };

    case "GetUserFestaApi":
      return { body: { userFestaData: null, userResultFestaData: null } };

    case "GetUserPassApi":
      return { body: { userId, userPassList: [] } };

    case "GetUserTicketLimitDateApi":
      return { body: { userTicketLimitDateList: [] } };

    case "GetUserNewItemApi":
      return { body: { userId, itemKind: 0, itemId: 0 } };

    case "GetUserNewItemListApi":
      return { body: { userId, userItemList: [] } };

    case "GetTransferFriendApi":
      return { body: { userId, transferFriendList: [] } };

    case "UpsertUserPassModeApi":
      return { body: { returnCode: 1, userPassList: [], userItemList: [], userTicketLimitDateList: [] } };

    case "UserPassModeEnterApi":
    case "UserPassModeExitApi":
      return { body: { returnCode: 1 } };

    case "UploadUserPlaylogApi": {
      if (userId > 0 && req.userPlaylog && typeof req.userPlaylog === "object") {
        const key = `user_${userId}_playlogs`;
        const logs = (await store.get<Record<string, unknown>[]>(key)) ?? [];
        logs.push({ ...(req.userPlaylog as Record<string, unknown>), savedAt: now });
        if (logs.length > 200) logs.splice(0, logs.length - 200);
        await store.put(key, logs);
      }
      return { body: { returnCode: 1, apiName } };
    }

    case "UpsertUserAllApi": {
      const payload = req.upsertUserAll as Record<string, unknown> | undefined;
      if (userId > 0 && payload && typeof payload === "object") {
        const profile = await loadProfile(store, userId, cfg);
        profile.isNew = false;

        if (Array.isArray(payload.userData) && payload.userData[0] && typeof payload.userData[0] === "object") {
          profile.detail = {
            ...profile.detail,
            ...(payload.userData[0] as Record<string, unknown>),
            lastRomVersion: cfg.romVersion,
            lastDataVersion: cfg.dataVersion,
            lastPlayDate: now,
          };
        }
        if (Array.isArray(payload.userExtend) && payload.userExtend[0] && typeof payload.userExtend[0] === "object") {
          profile.extend = { ...profile.extend, ...(payload.userExtend[0] as Record<string, unknown>) };
        }
        if (Array.isArray(payload.userOption) && payload.userOption[0] && typeof payload.userOption[0] === "object") {
          profile.option = { ...profile.option, ...(payload.userOption[0] as Record<string, unknown>) };
        }
        if (Array.isArray(payload.userRatingList) && payload.userRatingList[0] && typeof payload.userRatingList[0] === "object") {
          profile.rating = { ...profile.rating, ...(payload.userRatingList[0] as Record<string, unknown>) };
        }
        if (Array.isArray(payload.userActivityList) && payload.userActivityList[0] && typeof payload.userActivityList[0] === "object") {
          const act = payload.userActivityList[0] as { playList?: unknown[]; musicList?: unknown[] };
          profile.activity = {
            playList: Array.isArray(act.playList) ? act.playList : profile.activity.playList,
            musicList: Array.isArray(act.musicList) ? act.musicList : profile.activity.musicList,
          };
        }
        profile.characters = upsertByKey(profile.characters, payload.userCharacterList, (r) => String(num(r.characterId)));
        profile.maps = upsertByKey(profile.maps, payload.userMapList, (r) => String(num(r.mapId)));
        profile.items = upsertByKey(profile.items, payload.userItemList, (r) => `${num(r.itemKind)}_${num(r.itemId)}`);
        profile.favorites = upsertByKey(profile.favorites, payload.userFavoriteList, (r) => String(num(r.itemKind)));
        profile.favoriteItems = upsertByKey(
          profile.favoriteItems,
          payload.userFavoritemusicList,
          (r) => `${num(r.kind)}_${num(r.id)}`,
        );
        profile.courses = upsertByKey(profile.courses, payload.userCourseList, (r) => String(num(r.courseId)));
        profile.charges = upsertByKey(profile.charges, payload.userChargeList, (r) => String(num(r.chargeId)));
        profile.loginBonuses = upsertByKey(profile.loginBonuses, payload.userLoginBonusList, (r) => String(num(r.bonusId)));
        profile.intimate = upsertByKey(profile.intimate, payload.userIntimateList, (r) => String(num(r.partnerId)));
        profile.shopStock = upsertByKey(profile.shopStock, payload.userShopItemStockList, (r) => String(num(r.shopItemId)));
        if (Array.isArray(payload.userGhost) && payload.userGhost.length > 0) {
          profile.ghosts = payload.userGhost as Record<string, unknown>[];
        }

        await store.put(`user_${userId}_profile`, profile);

        if (Array.isArray(payload.userMusicDetailList) && payload.userMusicDetailList.length > 0) {
          const musicMap = await loadMusicMap(store, userId);
          for (const raw of payload.userMusicDetailList) {
            if (!raw || typeof raw !== "object") continue;
            const item = raw as Record<string, unknown>;
            const mKey = `${num(item.musicId)}_${num(item.level)}`;
            const prev = musicMap[mKey];
            musicMap[mKey] = {
              musicId: num(item.musicId),
              level: num(item.level),
              playCount: Math.max(prev?.playCount ?? 0, num(item.playCount, (prev?.playCount ?? 0) + 1)),
              achievement: Math.max(prev?.achievement ?? 0, num(item.achievement)),
              comboStatus: Math.max(prev?.comboStatus ?? 0, num(item.comboStatus)),
              syncStatus: Math.max(prev?.syncStatus ?? 0, num(item.syncStatus)),
              deluxscoreMax: Math.max(prev?.deluxscoreMax ?? 0, num(item.deluxscoreMax)),
              scoreRank: Math.max(prev?.scoreRank ?? 0, num(item.scoreRank)),
              extNum1: Math.max(prev?.extNum1 ?? 0, num(item.extNum1)),
            };
          }
          await store.put(`user_${userId}_music`, musicMap);
        }
      }
      return { body: { returnCode: 1, apiName } };
    }

    default:
      return { body: { returnCode: 1, apiName } };
  }
}
