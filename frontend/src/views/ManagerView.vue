<script setup>
import { ref, computed, onMounted, onBeforeUnmount, watch, nextTick } from 'vue'
import { useRouter } from 'vue-router'
import * as signalR from '@microsoft/signalr'
import QRCode from 'qrcode'
import ScheduleTimetableModal from '../components/ScheduleTimetableModal.vue'

const router = useRouter()
const hubUrl = import.meta.env.VITE_HUB_URL || 'http://localhost:5190/scoreHub'
const apiBaseUrl = hubUrl.replace(/\/scoreHub\/?$/i, '')

const STORAGE_CLEARED_KEY = 'manager_groups_cleared_v1'
const STORAGE_COURT_COUNT_KEY = 'manager_court_count_v1'
const STORAGE_DRAW_KEY = 'tournament_draw_groups_v1'
const STORAGE_TIMETABLE_KEY = 'tournament_saved_timetables_v1'

const safeStorageGet = (key) => {
      try {
        return typeof localStorage !== 'undefined' ? localStorage.getItem(key) : null
      } catch {
        return null
      }
}

const safeStorageSet = (key, val) => {
      try {
        if (typeof localStorage !== 'undefined') localStorage.setItem(key, val)
      } catch (e) {
        console.warn(`寫入 ${key} 失敗:`, e)
      }
}

const safeStorageRemove = (key) => {
      try {
        if (typeof localStorage !== 'undefined') localStorage.removeItem(key)
      } catch (e) {
        console.warn(`移除 ${key} 失敗:`, e)
      }
}

const isQrSectionExpanded = ref(false)
const isRegistrationSectionExpanded = ref(true)
const isQueueSectionExpanded = ref(true)
const isCourtsSectionExpanded = ref(true)
const isHistorySectionExpanded = ref(true)

const goToRegistrationHome = () => {
      const targetUrl = router.resolve('/register').href
      window.open(targetUrl, '_blank', 'noopener,noreferrer')
}

const goToDrawSettings = () => {
      router.push('/draw')
}

const createEmptyCourt = (index) => ({
      courtId: `court_${index}`,
      name: `第 ${index} 場地 (Court ${index})`,
      matchId: 'match_00',
      eventCategory: '男子單打',
      round: '預賽 / 小組賽',
      assignedAdmin: '尚未指派',
      teamA: '',
      teamB: '',
      teamAEntryId: null,
      teamBEntryId: null,
      scoreA: 0,
      scoreB: 0,
      setA: 0,
      setB: 0,
      currentSet: 1,
      server: 'A',
      status: '準備中',
      elapsedSeconds: 0,
      isSwapped: false,
      isSaved: false,
      isReadyForReferee: false
})

const getDefaultCourts = (count = 3) => {
      const result = []
      for (let i = 1; i <= count; i++) {
        result.push(createEmptyCourt(i))
      }
      return result
}

const savedCount = Number(safeStorageGet(STORAGE_COURT_COUNT_KEY))
const courtCount = ref(savedCount >= 1 && savedCount <= 8 ? savedCount : 4)
const isClearedBefore = ref(safeStorageGet(STORAGE_CLEARED_KEY) === 'true')

const courts = ref(getDefaultCourts(courtCount.value))

const customBaseOrigin = ref(
      typeof window !== 'undefined' ? window.location.origin : 'http://localhost:5173'
)
const boardQrCanvas = ref(null)
const adminQrCanvas = ref(null)
const reportQrCanvas = ref(null)
const copiedTarget = ref('')
const isTimetableOpen = ref(false)
const timetableSyncNonce = ref(0)

// 非阻斷式訊息（自動消失、不用確認）
const dispatchToast = ref('')
let dispatchToastTimer = null

const showDispatchToast = (message) => {
      dispatchToast.value = message
      if (dispatchToastTimer) clearTimeout(dispatchToastTimer)
      dispatchToastTimer = setTimeout(() => {
        dispatchToast.value = ''
        dispatchToastTimer = null
      }, 2600)
}

const cleanOriginUrl = computed(() =>
      (customBaseOrigin.value || '').trim().replace(/\/+$/, '')
)

const boardUrl = computed(() => `${cleanOriginUrl.value}/board?courts=${courtCount.value}`)
const adminUrl = computed(() => `${cleanOriginUrl.value}/admin?courts=${courtCount.value}`)
const reportUrl = computed(() => `${cleanOriginUrl.value}/report?courts=${courtCount.value}`)

const renderQrToCanvas = async (canvasEl, text) => {
      if (!canvasEl || !text) return
      try {
        await QRCode.toCanvas(canvasEl, text, {
          errorCorrectionLevel: 'M',
          margin: 2,
          width: 160,
          color: {
            dark: '#0f172a',
            light: '#ffffff'
          }
        })
      } catch (err) {
        console.error('產生 QR Code 失敗:', err)
      }
}

const refreshQrCodes = async () => {
      if (!isQrSectionExpanded.value) return
      await nextTick()
      await Promise.all([
        renderQrToCanvas(boardQrCanvas.value, boardUrl.value),
        renderQrToCanvas(adminQrCanvas.value, adminUrl.value),
        renderQrToCanvas(reportQrCanvas.value, reportUrl.value)
      ])
}

watch([boardUrl, adminUrl, reportUrl, isQrSectionExpanded], () => {
      refreshQrCodes()
}, { immediate: true })

const copyLink = async (targetKey, urlText) => {
      try {
        if (navigator?.clipboard?.writeText) {
          await navigator.clipboard.writeText(urlText)
          copiedTarget.value = targetKey
          setTimeout(() => {
            if (copiedTarget.value === targetKey) copiedTarget.value = ''
          }, 2000)
          return
        }
      } catch {
        // fallback below
      }
      window.prompt('請手動複製以下連結：', urlText)
}

const availableAdmins = ref([
      '裁判 A (王小明)',
      '裁判 B (李大華)',
      '裁判 C (張志豪)',
      '裁判 D (陳美玲)'
])
const newAdminName = ref('')

const registeredEntries = ref([])
const registrationsRoster = ref([])
const isLoadingEntries = ref(false)
const entriesLoadError = ref('')

const drawConfigsByCategory = ref({})

const DEFAULT_EVENT_TABS = ['男子雙打', '女子雙打', '女子單打', '男子單打', '混合雙打']
const selectedEventTab = ref('男子雙打')
const stageTab = ref('prelim')
const selectedPoolFilter = ref('ALL')
const entrySearchKeyword = ref('')
const targetCourtIdForDispatch = ref('court_1')

const selectedPlayoffTeams = ref([])
const playoffMatchesByCategory = ref({})
const isGeneratingPlayoff = ref(false)

const normalizePlayoffLabel = (raw, fallbackIdx) => {
      const s = String(raw || '').trim()
      const m = s.match(/複賽\s*(\d+)/)
      if (m) return `複賽${m[1]}`
      return `複賽${fallbackIdx}`
}

const restorePlayoffMatchesFromConfigs = (cfgMap) => {
      const restoredPlayoffs = { ...playoffMatchesByCategory.value }
      for (const [cat, cfg] of Object.entries(cfgMap || {})) {
        if (Array.isArray(cfg?.playoffMatches) && cfg.playoffMatches.length > 0) {
          restoredPlayoffs[cat] = cfg.playoffMatches.map((m, idx) => {
            const pNo = Number(m.playoffNumber || idx + 1) || idx + 1
            const label = normalizePlayoffLabel(m.poolName || m.round, pNo)
            return {
              playoffMatchId: m.drawMatchId || `${cat}_ko_db_${idx}`,
              playoffNumber: pNo,
              eventCategory: m.eventCategory || cat,
              poolId: 'playoff',
              poolName: label,
              stageType: 'playoff',
              stageCode: 'PLAYOFF',
              playoffRoundNumber: Number(m.playoffRoundNumber || m.roundCode || 1) || 1,
              roundCode: Number(m.roundCode || m.playoffRoundNumber || 1) || 1,
              bracketCode: m.bracketCode || 'PLAYOFF',
              round: label,
              slotAKey: m.slotAKey || '',
              slotBKey: m.slotBKey || '',
              slotALabel: m.slotALabel || '',
              slotBLabel: m.slotBLabel || '',
              teamA: m.teamA,
              teamB: m.teamB,
              teamAEntryId: m.teamAEntryId ?? null,
              teamBEntryId: m.teamBEntryId ?? null
            }
          })
        }
      }
      playoffMatchesByCategory.value = restoredPlayoffs
}

const loadDrawConfigsFromLocal = () => {
      try {
        const raw = safeStorageGet(STORAGE_DRAW_KEY)
        if (raw) {
          const parsed = JSON.parse(raw)
          if (parsed && typeof parsed === 'object') {
            drawConfigsByCategory.value = parsed
            restorePlayoffMatchesFromConfigs(parsed)
          }
        }
      } catch (e) {
        console.warn('讀取本機抽籤設定失敗:', e)
      }
}

const hasCategoryDraw = (tab) => {
      const cfg = drawConfigsByCategory.value[tab]
      return Boolean(cfg && Array.isArray(cfg.matches) && cfg.matches.length > 0)
}

const loadDrawConfigs = async () => {
      loadDrawConfigsFromLocal()
      try {
        const res = await fetch(`${apiBaseUrl}/api/matches/draw-configs`)
        if (res.ok) {
          const dbMap = await res.json()
          if (dbMap && typeof dbMap === 'object' && Object.keys(dbMap).length > 0) {
            const merged = { ...drawConfigsByCategory.value }
            for (const [cat, remoteCfg] of Object.entries(dbMap)) {
              const localCfg = merged[cat] || {}
              merged[cat] = {
                ...localCfg,
                ...remoteCfg,
                playoffConfig: remoteCfg?.playoffConfig || localCfg?.playoffConfig || null,
                playoffMatches:
                  Array.isArray(remoteCfg?.playoffMatches) && remoteCfg.playoffMatches.length > 0
                    ? remoteCfg.playoffMatches
                    : localCfg?.playoffMatches || []
              }
            }
            drawConfigsByCategory.value = merged
            restorePlayoffMatchesFromConfigs(drawConfigsByCategory.value)
            safeStorageSet(STORAGE_DRAW_KEY, JSON.stringify(drawConfigsByCategory.value))
          }
        }
      } catch (e) {
        console.warn('從後端讀取抽籤設定失敗，使用本機快取:', e)
      }
}

const eventTabs = computed(() => {
      const fromDb = registeredEntries.value
        .map((e) => (e.eventCategory || '').trim())
        .filter(Boolean)
      const fromDraw = Object.keys(drawConfigsByCategory.value || {})
      return Array.from(new Set([...DEFAULT_EVENT_TABS, ...fromDb, ...fromDraw]))
})

const currentCategoryDraw = computed(() => {
      return drawConfigsByCategory.value[selectedEventTab.value] || null
})

const activePlayoffRule = computed(() => {
      const cfg = currentCategoryDraw.value || {}
      const pCfg = cfg.playoffConfig || {}
      const pools = Array.isArray(cfg.pools) ? cfg.pools : []
      const rawAdvanceMap = pCfg.poolAdvanceMap || {}

      const poolAdvanceMap = {}
      pools.forEach((p, idx) => {
        const pid = p.poolId || `pool_${idx + 1}`
        const defaultAdv = pools.length === 1 ? 2 : 1
        poolAdvanceMap[pid] = Math.max(0, Number(rawAdvanceMap[pid] ?? defaultAdv) || 0)
      })

      const totalConfiguredQuota = Object.values(poolAdvanceMap).reduce(
        (sum, n) => sum + (Number(n) || 0),
        0
      )
      const placementMode = pCfg.placementMode || 'random_draw'

      return {
        poolAdvanceMap,
        totalConfiguredQuota,
        placementMode,
        placementModeLabel: placementMode === 'by_rank' ? '依名次/支線排定' : '隨機抽籤配對'
      }
})

const getCategoryEntryCount = (tab) => {
      return registeredEntries.value.filter((e) => e.eventCategory === tab).length
}

const handleSelectEventTab = (tab) => {
      selectedEventTab.value = tab
      selectedPoolFilter.value = 'ALL'
      selectedPlayoffTeams.value = []
      stageTab.value = 'prelim'
}

const togglePoolFilter = (poolId) => {
      selectedPoolFilter.value = selectedPoolFilter.value === poolId ? 'ALL' : poolId
}

const filteredDrawnMatches = computed(() => {
      const cfg = currentCategoryDraw.value
      if (!cfg || !Array.isArray(cfg.matches)) return []

      return cfg.matches.filter((m) => {
        const matchPool = selectedPoolFilter.value === 'ALL' || m.poolId === selectedPoolFilter.value
        if (!matchPool) return false

        const kw = entrySearchKeyword.value.trim().toLowerCase()
        if (!kw) return true

        return (
          (m.teamA || '').toLowerCase().includes(kw) ||
          (m.teamB || '').toLowerCase().includes(kw) ||
          (m.poolName || '').toLowerCase().includes(kw)
        )
      })
})

const loadRegisteredEntriesFromDb = async () => {
      isLoadingEntries.value = true
      entriesLoadError.value = ''
      try {
        const res = await fetch(`${apiBaseUrl}/api/matches/registered-entries`)
        if (!res.ok) throw new Error(`HTTP ${res.status}`)
        const data = await res.json()
        registeredEntries.value = Array.isArray(data) ? data : []

        if (
          !hasCategoryDraw(selectedEventTab.value) &&
          getCategoryEntryCount(selectedEventTab.value) === 0
        ) {
          const drawnCat = eventTabs.value.find((t) => hasCategoryDraw(t))
          const regCat = eventTabs.value.find((t) => getCategoryEntryCount(t) > 0)
          const nextTab = drawnCat || regCat
          if (nextTab) selectedEventTab.value = nextTab
        }
        stageTab.value = 'prelim'
      } catch (e) {
        console.error('從後端撈取已報名組別失敗', e)
        entriesLoadError.value = '無法載入報名資料，請確認後端 API 是否已啟動。'
      } finally {
        isLoadingEntries.value = false
      }
}

const loadRegistrationsRoster = async () => {
      const endpoints = [
        `${apiBaseUrl}/api/registrations`,
        `${apiBaseUrl}/api/matches/registrations`
      ]
      for (const url of endpoints) {
        try {
          const res = await fetch(url)
          if (!res.ok) continue
          const data = await res.json()
          const list = Array.isArray(data)
            ? data
            : (Array.isArray(data?.items) ? data.items : (Array.isArray(data?.data) ? data.data : []))
          if (Array.isArray(list)) {
            registrationsRoster.value = list
            return
          }
        } catch {
          // ignore fallback error
        }
      }
}

const waitingMatches = ref([])
const dbMaxMatchNumber = ref(0)
const nextAutoMatchId = ref('match_01')

const matchHistory = ref([])
const searchQuery = ref('')
const historyCategoryFilter = ref('ALL')
const historyGenderFilter = ref('ALL')
const historyStageFilter = ref('ALL') // ALL | PRELIM | PLAYOFF

const normalizeGender = (val) => {
      const s = String(val ?? '').trim().toLowerCase()
      if (!s) return ''
      if (s === '女' || s === 'f' || s === 'female' || s === 'woman' || s === 'girl') return '女'
      if (s === '男' || s === 'm' || s === 'male' || s === 'man' || s === 'boy') return '男'
      return ''
}

const normalizeNameKey = (name) => String(name || '').trim().toLowerCase()

const extractPlayerNames = (teamName) =>
      String(teamName || '')
        .replace(/（[^）]*）|\([^)]*\)/g, '')
        .split(/[/／+&、,，]/)
        .map((s) => s.trim())
        .filter(Boolean)

const genderByPlayerName = computed(() => {
      const map = new Map()
      registrationsRoster.value.forEach((row) => {
        const name = String(row?.name ?? row?.playerName ?? '').trim()
        const g = normalizeGender(row?.gender ?? row?.sex)
        if (name && g) map.set(normalizeNameKey(name), g)
      })
      return map
})

const normalizeTeamToken = (name) => String(name || '').trim().toLowerCase()

const resolveMatchStageCode = (item, fallbackStageCode = '') => {
      const rawStage = String(item?.stageCode || item?.stageType || '').trim().toUpperCase()
      if (rawStage === 'PLAYOFF' || rawStage === 'KNOCKOUT' || rawStage === 'FINAL') return 'PLAYOFF'
      if (rawStage === 'PRELIM' || rawStage === 'GROUP' || rawStage === 'POOL') return 'PRELIM'

      const stageText = `${item?.round || ''} ${item?.poolName || ''}`
      if (/複賽|決賽|準決賽|會師|晉級|淘汰|八強|四強|冠亞|季軍/.test(stageText)) return 'PLAYOFF'
      if (/預賽|初賽|循環|小組/.test(stageText)) return 'PRELIM'

      const cleanFallback = String(fallbackStageCode || '').trim().toUpperCase()
      return cleanFallback === 'PLAYOFF' || cleanFallback === 'PRELIM' ? cleanFallback : 'PRELIM'
}

const getHistoryStageMeta = (record) => {
      const code = resolveMatchStageCode(record)
      if (code === 'PLAYOFF') {
        return {
          code: 'PLAYOFF',
          label: '複賽 / 淘汰',
          roundText: String(record?.round || '').trim() || '複賽'
        }
      }
      return {
        code: 'PRELIM',
        label: '初賽 / 預賽',
        roundText: String(record?.round || '').trim() || '預賽 / 小組賽'
      }
}

const inferRecordGenders = (rec) => {
      const genders = new Set()
      const direct = normalizeGender(rec?.gender ?? rec?.playerGender)
      if (direct) genders.add(direct)

      const cat = String(rec?.eventCategory ?? '')
      if (cat.includes('男子') || cat.includes('男單') || cat.includes('男雙')) genders.add('男')
      if (cat.includes('女子') || cat.includes('女單') || cat.includes('女雙')) genders.add('女')
      if (cat.includes('混合') || cat.includes('混雙')) {
        genders.add('男')
        genders.add('女')
      }

      const players = [
        ...extractPlayerNames(rec?.teamA),
        ...extractPlayerNames(rec?.teamB)
      ]
      players.forEach((pName) => {
        const g = genderByPlayerName.value.get(normalizeNameKey(pName))
        if (g) genders.add(g)
      })

      return Array.from(genders)
}

const historyCategoryOptions = computed(() => {
      const fromRecords = matchHistory.value
        .map((r) => String(r?.eventCategory || '').trim())
        .filter(Boolean)
      return Array.from(new Set([...DEFAULT_EVENT_TABS, ...fromRecords]))
})

const buildStagePairToken = (category, stageCode, teamA, teamB) => {
      const a = normalizeTeamToken(teamA)
      const b = normalizeTeamToken(teamB)
      if (!a || !b) return ''
      const cat = normalizeTeamToken(category) || '*'
      const stage = stageCode || 'PRELIM'
      return `${cat}::${stage}::${[a, b].sort().join('__vs__')}`
}

const isMatchAlreadyFinished = (drawnMatch, fallbackStageCode = '') => {
      const cat = drawnMatch?.eventCategory || selectedEventTab.value || ''
      const stageCode = resolveMatchStageCode(drawnMatch, fallbackStageCode)
      const targetKey = buildStagePairToken(cat, stageCode, drawnMatch?.teamA, drawnMatch?.teamB)
      const targetFallbackKey = buildStagePairToken('', stageCode, drawnMatch?.teamA, drawnMatch?.teamB)
      if (!targetKey) return false

      return (matchHistory.value || []).some((rec) => {
        const recStage = resolveMatchStageCode(rec)
        const recCategory = normalizeTeamToken(rec?.eventCategory)
        const targetCategory = normalizeTeamToken(cat)
        const categoryMatches =
          !recCategory || !targetCategory || recCategory === targetCategory
        const recPairKey = buildStagePairToken('', recStage, rec?.teamA, rec?.teamB)
        const stageAndPairMatch =
          recPairKey === targetFallbackKey ||
          buildStagePairToken(rec?.eventCategory, recStage, rec?.teamA, rec?.teamB) === targetKey
        return categoryMatches && stageAndPairMatch
      })
}

const isDrawnMatchFinished = (drawnMatch, fallbackStageCode = '') =>
      isMatchAlreadyFinished(drawnMatch, fallbackStageCode)

const poolStandingsByCategory = computed(() => {
      const cfg = currentCategoryDraw.value
      const cat = selectedEventTab.value
      const pools = Array.isArray(cfg?.pools) ? cfg.pools : []
      const advanceMap = activePlayoffRule.value.poolAdvanceMap || {}

      const teamToPool = new Map()
      for (const p of pools) {
        for (const t of p.teams || []) {
          const name = (t.displayTeamName || t.name || '').trim()
          if (name) teamToPool.set(name, { poolId: p.poolId, poolName: p.poolName })
        }
      }

      const statsMap = new Map()
      const ensureTeam = (teamName, poolInfo) => {
        const clean = (teamName || '').trim()
        if (!clean) return null
        if (!statsMap.has(clean)) {
          const inferredPool =
            poolInfo || teamToPool.get(clean) || { poolId: 'pool_other', poolName: '其他 / 未分組' }
          statsMap.set(clean, {
            teamName: clean,
            poolId: inferredPool.poolId,
            poolName: inferredPool.poolName,
            wins: 0,
            losses: 0,
            played: 0,
            setDiff: 0,
            pointDiff: 0
          })
        }
        return statsMap.get(clean)
      }

      for (const p of pools) {
        for (const t of p.teams || []) {
          ensureTeam(t.displayTeamName || t.name, { poolId: p.poolId, poolName: p.poolName })
        }
      }

      for (const rec of matchHistory.value) {
        const recCat = (rec.eventCategory || '').trim()
        const isKnockoutRecord =
          resolveMatchStageCode(rec) === 'PLAYOFF' ||
          (rec.round || '').includes('複賽') ||
          (rec.round || '').includes('決賽') ||
          (rec.round || '').includes('準決賽')
        if (isKnockoutRecord) continue
        if (recCat && recCat !== cat) continue

        const aName = (rec.teamA || '').trim()
        const bName = (rec.teamB || '').trim()
        if (!aName || !bName) continue
        if (!recCat && !teamToPool.has(aName) && !teamToPool.has(bName)) continue

        const statA = ensureTeam(aName)
        const statB = ensureTeam(bName)
        if (!statA || !statB) continue

        statA.played += 1
        statB.played += 1

        const setA = Number(rec.setA) || 0
        const setB = Number(rec.setB) || 0
        const scoreA = Number(rec.scoreA) || 0
        const scoreB = Number(rec.scoreB) || 0

        statA.setDiff += setA - setB
        statB.setDiff += setB - setA
        statA.pointDiff += scoreA - scoreB
        statB.pointDiff += scoreB - scoreA

        const winner = (rec.winner || '').trim()
        if (winner === aName || (winner === '平手' && (setA > setB || (setA === setB && scoreA > scoreB)))) {
          statA.wins += 1
          statB.losses += 1
        } else if (winner === bName || (winner === '平手' && (setB > setA || (setA === setB && scoreB > scoreA)))) {
          statB.wins += 1
          statA.losses += 1
        }
      }

      const grouped = new Map()
      for (const p of pools) {
        grouped.set(p.poolId, {
          poolId: p.poolId,
          poolName: p.poolName,
          advanceQuota: Math.max(0, Number(advanceMap[p.poolId] ?? (pools.length === 1 ? 2 : 1)) || 0),
          rows: []
        })
      }

      for (const row of statsMap.values()) {
        if (!grouped.has(row.poolId)) {
          grouped.set(row.poolId, {
            poolId: row.poolId,
            poolName: row.poolName,
            advanceQuota: Math.max(0, Number(advanceMap[row.poolId] ?? 1) || 0),
            rows: []
          })
        }
        grouped.get(row.poolId).rows.push(row)
      }

      const result = []
      for (const group of grouped.values()) {
        group.rows.sort((a, b) => {
          if (b.wins !== a.wins) return b.wins - a.wins
          if (b.setDiff !== a.setDiff) return b.setDiff - a.setDiff
          if (b.pointDiff !== a.pointDiff) return b.pointDiff - a.pointDiff
          return a.teamName.localeCompare(b.teamName, 'zh-Hant')
        })
        group.rows.forEach((r, idx) => {
          r.rank = idx + 1
          r.isConfiguredAdvancer = idx < group.advanceQuota
        })
        result.push(group)
      }

      return result
})

const currentPlayoffMatches = computed(() => {
      return playoffMatchesByCategory.value[selectedEventTab.value] || []
})

const arrangeSelectedTeamsBySettings = (checkedTeamNames, standingsGroups, rule) => {
      const uniqueChecked = Array.from(
        new Set((checkedTeamNames || []).map((n) => String(n || '').trim()).filter(Boolean))
      )

      const rankLookup = new Map()
      standingsGroups.forEach((grp, gIdx) => {
        ;(grp.rows || []).forEach((row) => {
          rankLookup.set(row.teamName, { poolIndex: gIdx, rank: row.rank || 999 })
        })
      })

      if (rule.placementMode === 'by_rank') {
        return [...uniqueChecked].sort((a, b) => {
          const infoA = rankLookup.get(a) || { poolIndex: 99, rank: 999 }
          const infoB = rankLookup.get(b) || { poolIndex: 99, rank: 999 }
          if (infoA.rank !== infoB.rank) return infoA.rank - infoB.rank
          if (infoA.poolIndex !== infoB.poolIndex) return infoA.poolIndex - infoB.poolIndex
          return a.localeCompare(b, 'zh-Hant')
        })
      }

      const shuffled = [...uniqueChecked]
      for (let i = shuffled.length - 1; i > 0; i--) {
        const j = Math.floor(Math.random() * (i + 1))
        ;[shuffled[i], shuffled[j]] = [shuffled[j], shuffled[i]]
      }
      return shuffled
}

const patchPlayoffSlotsOnly = (rows, categoryName, playoffMatches) => {
      if (!Array.isArray(rows) || rows.length === 0) return []
      const matchesList = Array.isArray(playoffMatches) ? playoffMatches : []
      if (matchesList.length === 0) return rows

      const byLabel = new Map()
      matchesList.forEach((pm, idx) => {
        const pNo = Number(pm.playoffNumber || idx + 1) || idx + 1
        const label = normalizePlayoffLabel(pm.poolName || pm.round, pNo)
        byLabel.set(label, { ...pm, poolName: label, round: label })
      })

      let seqFallback = 0

      return rows.map((row) => {
        const cells = Array.isArray(row?.cells) ? row.cells : []
        const nextCells = cells.map((cell) => {
          if (!cell) return null
          const isSameCat = !cell.eventCategory || cell.eventCategory === categoryName
          const isPlayoffCell =
            String(cell.stageCode || '').toUpperCase() === 'PLAYOFF' ||
            /複賽\s*\d*/.test(String(cell.poolName || cell.round || ''))

          if (!isSameCat || !isPlayoffCell) return cell

          const label = normalizePlayoffLabel(cell.poolName || cell.round, seqFallback + 1)
          const replacement = byLabel.get(label) || matchesList[seqFallback++]
          if (!replacement) return cell

          const repLabel = normalizePlayoffLabel(replacement.poolName || replacement.round, seqFallback)
          return {
            ...cell,
            stageCode: 'PLAYOFF',
            poolName: repLabel,
            round: repLabel,
            teamA: replacement.teamA,
            teamB: replacement.teamB,
            teamAEntryId: replacement.teamAEntryId ?? null,
            teamBEntryId: replacement.teamBEntryId ?? null
          }
        })
        return { ...row, cells: nextCells }
      })
}

const syncUpdatedTimetableAfterPlayoffChange = async (categoryName, updatedDrawMap) => {
      const playoffMatches = updatedDrawMap?.[categoryName]?.playoffMatches || []
      if (!Array.isArray(playoffMatches) || playoffMatches.length === 0) return

      let localCache = {}
      try {
        localCache = JSON.parse(safeStorageGet(STORAGE_TIMETABLE_KEY) || '{}') || {}
      } catch {
        localCache = {}
      }

      const keysToRefresh = Array.from(
        new Set(['ALL', `cat_${categoryName}`, ...Object.keys(localCache || {})])
      )
      const nowLabel = new Date().toLocaleString('zh-TW', { hour12: false })

      for (const key of keysToRefresh) {
        let baseMeta = localCache[key] || null
        if (!baseMeta || !Array.isArray(baseMeta.rows) || baseMeta.rows.length === 0) {
          try {
            const getRes = await fetch(
              `${apiBaseUrl}/api/matches/timetables?timetableKey=${encodeURIComponent(key)}`
            )
            if (getRes.ok) {
              const fetched = await getRes.json()
              if (fetched?.exists && Array.isArray(fetched.rows) && fetched.rows.length > 0) {
                baseMeta = fetched
              }
            }
          } catch {
            // 忽略無紀錄的 key
          }
        }

        if (!baseMeta || !Array.isArray(baseMeta.rows) || baseMeta.rows.length === 0) continue

        const patchedRows = patchPlayoffSlotsOnly(baseMeta.rows, categoryName, playoffMatches)
        const updatedPayload = {
          ...baseMeta,
          timetableKey: key,
          rows: patchedRows,
          updatedAt: nowLabel
        }

        localCache[key] = updatedPayload

        try {
          await fetch(`${apiBaseUrl}/api/matches/timetables`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(updatedPayload)
          })
        } catch (err) {
          console.warn(`同步更新時間表 (${key}) 失敗:`, err)
        }
      }

      safeStorageSet(STORAGE_TIMETABLE_KEY, JSON.stringify(localCache))
      timetableSyncNonce.value += 1
}

const generatePlayoffDraw = async () => {
      if (isGeneratingPlayoff.value) return
      const category = selectedEventTab.value
      const rule = activePlayoffRule.value
      const existingCfg = drawConfigsByCategory.value[category] || {}
      const existingPlayoffMatches = Array.isArray(existingCfg.playoffMatches) ? existingCfg.playoffMatches : []

      const uniqueChecked = Array.from(
        new Set((selectedPlayoffTeams.value || []).map((n) => String(n || '').trim()).filter(Boolean))
      )

      if (uniqueChecked.length < 2) {
        alert('請先勾選至少 2 支晉級隊伍再產生複賽對戰！')
        return
      }

      const teamMetaMap = new Map()
      ;(poolStandingsByCategory.value || []).forEach((grp) => {
        ;(grp.rows || []).forEach((row) => {
          teamMetaMap.set(String(row.teamName || '').trim(), {
            poolId: grp.poolId,
            poolName: grp.poolName,
            rank: Number(row.rank || 999)
          })
        })
      })

      isGeneratingPlayoff.value = true
      try {
        let pairs = []
        const remainingPool = [...uniqueChecked]

        const pickTeamForSlot = (slotKey, slotLabel) => {
          const m = String(slotKey || '').match(/^(pool_\d+)_rank_(\d+)$/) ||
                    String(slotLabel || '').match(/^(.+?組)第(\d+)名$/)
          if (m) {
            const targetPool = m[1]
            const targetRank = Number(m[2])
            const idx = remainingPool.findIndex((name) => {
              const meta = teamMetaMap.get(name)
              if (!meta) return false
              const poolMatch = meta.poolId === targetPool || meta.poolName === targetPool
              return poolMatch && meta.rank === targetRank
            })
            if (idx !== -1) return remainingPool.splice(idx, 1)[0]
          }
          return remainingPool.shift() || '待定'
        }

        if (existingPlayoffMatches.length > 0 && (existingPlayoffMatches[0].slotAKey || existingPlayoffMatches[0].slotALabel)) {
          pairs = existingPlayoffMatches.map((pm, idx) => {
            const pNo = Number(pm.playoffNumber || idx + 1) || idx + 1
            const label = normalizePlayoffLabel(pm.poolName || pm.round, pNo)
            return {
              playoffMatchId: pm.drawMatchId || `${category}_ko_${Date.now()}_${pNo}`,
              playoffNumber: pNo,
              eventCategory: category,
              poolId: 'playoff',
              poolName: label,
              stageType: 'playoff',
              stageCode: 'PLAYOFF',
              playoffRoundNumber: Number(pm.playoffRoundNumber || 1) || 1,
              roundCode: Number(pm.roundCode || 1) || 1,
              bracketCode: pm.bracketCode || 'PLAYOFF_R1',
              round: label,
              slotAKey: pm.slotAKey || '',
              slotBKey: pm.slotBKey || '',
              slotALabel: pm.slotALabel || '',
              slotBLabel: pm.slotBLabel || '',
              teamA: pickTeamForSlot(pm.slotAKey, pm.slotALabel),
              teamB: pickTeamForSlot(pm.slotBKey, pm.slotBLabel)
            }
          })
        } else {
          const orderedTeams = arrangeSelectedTeamsBySettings(
            uniqueChecked,
            poolStandingsByCategory.value,
            rule
          )
          for (let i = 0, pNo = 1; i + 1 < orderedTeams.length; i += 2, pNo++) {
            const label = `複賽${pNo}`
            pairs.push({
              playoffMatchId: `${category}_ko_${Date.now()}_${pNo}`,
              playoffNumber: pNo,
              eventCategory: category,
              poolId: 'playoff',
              poolName: label,
              stageType: 'playoff',
              stageCode: 'PLAYOFF',
              playoffRoundNumber: 1,
              roundCode: 1,
              bracketCode: 'PLAYOFF_R1',
              round: label,
              teamA: orderedTeams[i],
              teamB: orderedTeams[i + 1]
            })
          }
        }

        playoffMatchesByCategory.value = {
          ...playoffMatchesByCategory.value,
          [category]: pairs
        }

        const playoffPayloadMatches = pairs.map((pm, idx) => ({
          drawMatchId: pm.playoffMatchId,
          playoffNumber: idx + 1,
          poolId: 'playoff',
          poolName: pm.poolName,
          eventCategory: category,
          stageType: 'playoff',
          stageCode: 'PLAYOFF',
          playoffRoundNumber: pm.playoffRoundNumber || 1,
          roundCode: pm.roundCode || 1,
          bracketCode: pm.bracketCode || 'PLAYOFF_R1',
          round: pm.round,
          slotAKey: pm.slotAKey || '',
          slotBKey: pm.slotBKey || '',
          slotALabel: pm.slotALabel || '',
          slotBLabel: pm.slotBLabel || '',
          teamA: pm.teamA,
          teamB: pm.teamB,
          sortOrder: idx + 1
        }))

        const updatedDrawMap = {
          ...drawConfigsByCategory.value,
          [category]: {
            ...existingCfg,
            eventCategory: category,
            playoffMatches: playoffPayloadMatches,
            updatedAt: new Date().toLocaleString('zh-TW', { hour12: false })
          }
        }
        drawConfigsByCategory.value = updatedDrawMap
        safeStorageSet(STORAGE_DRAW_KEY, JSON.stringify(updatedDrawMap))

        console.log('SAVE PLAYOFF:', category, playoffPayloadMatches)

        const res = await fetch(`${apiBaseUrl}/api/matches/draw-configs`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            eventCategory: category,
            roundLabel: '複賽',
            isPlayoff: true,
            playoffConfig: existingCfg.playoffConfig || null,
            matches: playoffPayloadMatches
          })
        })

        const respText = await res.text()
        console.log('SAVE PLAYOFF RESP:', res.status, respText)

        if (!res.ok) throw new Error(respText || `HTTP ${res.status}`)

        await syncUpdatedTimetableAfterPlayoffChange(category, updatedDrawMap)
        alert(`✅ 已更新「${category}」複賽對戰（${pairs.length} 場），並保留原時間表僅替換複賽隊伍！`)
      } catch (e) {
        console.error('儲存複賽對戰失敗:', e)
        alert(`⚠️ 複賽對戰已在畫面產生，但寫入資料庫失敗：${e.message || '請檢查後端連線'}`)
      } finally {
        isGeneratingPlayoff.value = false
      }
}

const formatMatchIdByNumber = (num) => (num < 10 ? `match_0${num}` : `match_${num}`)
const extractMatchNumber = (matchId) => {
      if (!matchId) return 0
      const m = String(matchId).match(/(\d+)$/)
      return m ? Number(m[1]) : 0
}

const computeNextMatchId = () => {
      let maxNum = dbMaxMatchNumber.value
      for (const w of waitingMatches.value) maxNum = Math.max(maxNum, extractMatchNumber(w.id))
      for (const c of courts.value) maxNum = Math.max(maxNum, extractMatchNumber(c.matchId))
      for (const h of matchHistory.value) maxNum = Math.max(maxNum, extractMatchNumber(h.matchId))
      return formatMatchIdByNumber(maxNum + 1)
}

const refreshNextMatchIdFromDb = async () => {
      try {
        const res = await fetch(`${apiBaseUrl}/api/matches/next-id`)
        if (res.ok) {
          const data = await res.json()
          dbMaxMatchNumber.value = Number(data.maxNumber) || 0
        }
      } catch (e) {
        console.warn('無法從後端取得 next-id，改以本地現有資料推算', e)
      }
      nextAutoMatchId.value = computeNextMatchId()
}

const broadcastCourtUpdate = async (court, options = {}) => {
      if (connection && connection.state === signalR.HubConnectionState.Connected) {
        try {
          const cleanAdmin =
            court.assignedAdmin && court.assignedAdmin !== '尚未指派'
              ? court.assignedAdmin.trim()
              : ''

          await connection.invoke('UpdateScore', {
            courtId: court.courtId,
            matchId: court.matchId,
            eventCategory: court.eventCategory || '男子單打',
            round: court.round || '預賽 / 小組賽',
            assignedAdmin: court.assignedAdmin || '尚未指派',
            refereeName: cleanAdmin,
            isSwapped: Boolean(court.isSwapped),
            teamAScore: court.scoreA,
            teamBScore: court.scoreB,
            setA: court.setA,
            setB: court.setB,
            currentSet: court.currentSet,
            server: court.server,
            teamAName: court.teamA || '',
            teamBName: court.teamB || '',
            status: court.status,
            elapsedSeconds: court.elapsedSeconds,
            isReadyForReferee: Boolean(court.isReadyForReferee)
          })
        } catch (err) {
          console.error('廣播場地更新失敗:', err)
        }
      } else if (!options.silentNoConnection) {
        showDispatchToast('⚠️ SignalR 尚未連線，已先更新本機畫面')
      }
}

const dispatchDrawnMatchToCourt = async (drawnMatch, explicitCourtId = null, fallbackStageCode = '') => {
      if (isMatchAlreadyFinished(drawnMatch, fallbackStageCode)) {
        showDispatchToast(`⚠️ ${drawnMatch.teamA} VS ${drawnMatch.teamB} 已在歷史紀錄，無法重複上場`)
        return
      }

      const chosenCourtId = explicitCourtId || targetCourtIdForDispatch.value
      const court = courts.value.find((c) => c.courtId === chosenCourtId) || courts.value[0]
      if (!court) return

      if (court.status === '已結束' && !court.isSaved) {
        if (!confirm(`⚠️ ${court.name} 的上一場比賽尚未儲存紀錄！確定要覆蓋嗎？`)) return
      }

      const stageCode = resolveMatchStageCode(drawnMatch, fallbackStageCode)
      court.matchId = computeNextMatchId()
      court.eventCategory = drawnMatch.eventCategory || selectedEventTab.value
      court.round =
        drawnMatch.round ||
        drawnMatch.poolName ||
        (stageCode === 'PLAYOFF' || stageTab.value === 'knockout' ? '複賽' : '預賽 / 小組賽')
      court.teamA = drawnMatch.teamA
      court.teamB = drawnMatch.teamB
      court.teamAEntryId = drawnMatch.teamAEntryId ?? null
      court.teamBEntryId = drawnMatch.teamBEntryId ?? null
      court.scoreA = 0
      court.scoreB = 0
      court.setA = 0
      court.setB = 0
      court.currentSet = 1
      court.server = 'A'
      court.status = '準備中'
      court.elapsedSeconds = 0
      court.isSwapped = false
      court.isSaved = false
      court.isReadyForReferee = false

      safeStorageRemove(STORAGE_CLEARED_KEY)
      isClearedBefore.value = false

      await broadcastCourtUpdate(court, { silentNoConnection: true })
      nextAutoMatchId.value = computeNextMatchId()

      showDispatchToast(
        `✅ 已將「${court.teamA} VS ${court.teamB}」帶入${court.name}（${court.matchId}）`
      )
}

const addDrawnMatchToWaitingQueue = (drawnMatch, fallbackStageCode = '') => {
      if (isMatchAlreadyFinished(drawnMatch, fallbackStageCode)) {
        showDispatchToast(`⚠️ ${drawnMatch.teamA} VS ${drawnMatch.teamB} 已在歷史紀錄，無法加入等待區`)
        return
      }

      const stageCode = resolveMatchStageCode(drawnMatch, fallbackStageCode)
      const matchId = computeNextMatchId()
      waitingMatches.value.push({
        id: matchId,
        eventCategory: drawnMatch.eventCategory || selectedEventTab.value,
        round:
          drawnMatch.round ||
          drawnMatch.poolName ||
          (stageCode === 'PLAYOFF' || stageTab.value === 'knockout' ? '複賽' : '預賽 / 小組賽'),
        stageCode,
        teamA: drawnMatch.teamA,
        teamB: drawnMatch.teamB,
        teamAEntryId: drawnMatch.teamAEntryId ?? null,
        teamBEntryId: drawnMatch.teamBEntryId ?? null
      })

      safeStorageRemove(STORAGE_CLEARED_KEY)
      isClearedBefore.value = false
      nextAutoMatchId.value = computeNextMatchId()

      showDispatchToast(`📥 已將「${drawnMatch.teamA} VS ${drawnMatch.teamB}」加入等待區（${matchId}）`)
}

const handleTimetableDispatchToCourt = async (drawnMatch, courtId) => {
      await dispatchDrawnMatchToCourt(drawnMatch, courtId)
      // 不關閉時間表，方便連續帶入人員到各場地
}

const enrichedHistory = computed(() => {
      return matchHistory.value.map((record, idx) => {
        const stageMeta = getHistoryStageMeta(record)
        const genders = inferRecordGenders(record)
        return {
          ...record,
          _key: record?.recordId ?? `${record?.matchId || 'hist'}_${idx}`,
          _stageMeta: stageMeta,
          _genders: genders
        }
      })
})

const filteredHistory = computed(() => {
      const kw = searchQuery.value.toLowerCase().trim()
      return enrichedHistory.value.filter((record) => {
        if (historyCategoryFilter.value !== 'ALL' && String(record.eventCategory || '').trim() !== historyCategoryFilter.value) {
          return false
        }
        if (historyStageFilter.value !== 'ALL' && record._stageMeta.code !== historyStageFilter.value) {
          return false
        }
        if (historyGenderFilter.value !== 'ALL' && !record._genders.includes(historyGenderFilter.value)) {
          return false
        }
        if (!kw) return true
        return (
          String(record.matchId || '').toLowerCase().includes(kw) ||
          String(record.teamA || '').toLowerCase().includes(kw) ||
          String(record.teamB || '').toLowerCase().includes(kw) ||
          String(record.round || '').toLowerCase().includes(kw) ||
          String(record._stageMeta.label || '').toLowerCase().includes(kw) ||
          String(record.assignedAdmin || '').toLowerCase().includes(kw) ||
          String(record.courtName || '').toLowerCase().includes(kw) ||
          (record.eventCategory && String(record.eventCategory).toLowerCase().includes(kw))
        )
      })
})

const historyFilterStats = computed(() => {
      const list = filteredHistory.value
      return {
        total: list.length,
        prelim: list.filter((r) => r._stageMeta.code === 'PRELIM').length,
        playoff: list.filter((r) => r._stageMeta.code === 'PLAYOFF').length
      }
})

const resetHistoryFilters = () => {
      historyCategoryFilter.value = 'ALL'
      historyGenderFilter.value = 'ALL'
      historyStageFilter.value = 'ALL'
      searchQuery.value = ''
}

let connection = null

const formatTime = (totalSeconds) => {
      const safe = Math.max(0, Number(totalSeconds) || 0)
      const mins = Math.floor(safe / 60)
      const secs = safe % 60
      return `${mins.toString().padStart(2, '0')}:${secs.toString().padStart(2, '0')}`
}

const loadHistoryFromDb = async () => {
      try {
        const res = await fetch(`${apiBaseUrl}/api/matches/history`)
        if (!res.ok) throw new Error(`HTTP ${res.status}`)
        const data = await res.json()
        matchHistory.value = Array.isArray(data) ? data : []
      } catch (e) {
        console.error('撈取歷史紀錄失敗', e)
      }
}

const subscribeAndSyncCourt = async (court) => {
      if (!connection || connection.state !== signalR.HubConnectionState.Connected) return

      await connection.invoke('JoinCourt', court.courtId)
      const state = await connection.invoke('GetCourtInfo', court.courtId)

      if (state && state.teamAName && state.teamAName !== '尚未設定隊伍 A') {
        court.matchId = state.matchId || court.matchId
        if (state.eventCategory) court.eventCategory = state.eventCategory
        if (state.round) court.round = state.round
        if (state.assignedAdmin) court.assignedAdmin = state.assignedAdmin
        else if (state.refereeName) court.assignedAdmin = state.refereeName
        court.scoreA = state.teamAScore ?? 0
        court.scoreB = state.teamBScore ?? 0
        court.setA = state.setA ?? 0
        court.setB = state.setB ?? 0
        court.currentSet = state.currentSet ?? 1
        court.teamA = state.teamAName
        court.teamB = state.teamBName
        court.status = state.status || '準備中'
        court.elapsedSeconds = state.elapsedSeconds ?? 0
        court.isSwapped = Boolean(state.isSwapped)
        court.isSaved = matchHistory.value.some((h) => h.matchId === court.matchId)
        court.isReadyForReferee = Boolean(state.isReadyForReferee)
      } else {
        await broadcastCourtUpdate(court, { silentNoConnection: true })
      }
}

onMounted(async () => {
      await refreshQrCodes()
      await Promise.all([
        loadDrawConfigs(),
        loadRegisteredEntriesFromDb(),
        loadRegistrationsRoster(),
        loadHistoryFromDb(),
        refreshNextMatchIdFromDb()
      ])

      connection = new signalR.HubConnectionBuilder()
        .withUrl(hubUrl)
        .withAutomaticReconnect()
        .build()

      connection.on('ReceiveScoreUpdate', (state) => {
        const targetCourt = courts.value.find((c) => c.courtId === state.courtId)
        if (targetCourt) {
          if (targetCourt.status === '已結束' && state.status !== '已結束') {
            targetCourt.isSaved = false
          }
          targetCourt.matchId = state.matchId
          if (state.eventCategory) targetCourt.eventCategory = state.eventCategory
          if (state.round) targetCourt.round = state.round
          if (state.assignedAdmin) targetCourt.assignedAdmin = state.assignedAdmin
          else if (state.refereeName) targetCourt.assignedAdmin = state.refereeName
          targetCourt.scoreA = state.teamAScore
          targetCourt.scoreB = state.teamBScore
          targetCourt.setA = state.setA
          targetCourt.setB = state.setB
          targetCourt.currentSet = state.currentSet
          targetCourt.server = state.server
          targetCourt.teamA = state.teamAName
          targetCourt.teamB = state.teamBName
          targetCourt.status = state.status
          targetCourt.elapsedSeconds = state.elapsedSeconds
          if (typeof state.isSwapped === 'boolean') targetCourt.isSwapped = state.isSwapped
          targetCourt.isReadyForReferee = Boolean(state.isReadyForReferee)
          nextAutoMatchId.value = computeNextMatchId()
        }
      })

      try {
        await connection.start()
        for (const court of courts.value) {
          await subscribeAndSyncCourt(court)
        }
        nextAutoMatchId.value = computeNextMatchId()
      } catch (err) {
        console.error('大會管理端連線失敗:', err)
      }
})

onBeforeUnmount(async () => {
      if (dispatchToastTimer) {
        clearTimeout(dispatchToastTimer)
        dispatchToastTimer = null
      }
      if (connection) {
        try {
          await connection.stop()
        } catch {
          // 忽略卸載時中斷錯誤
        }
        connection = null
      }
})

const updateCourtCount = async (newCount) => {
      const targetCount = Math.max(1, Math.min(8, Number(newCount) || 1))
      const currentLen = courts.value.length
      if (targetCount === currentLen) return

      if (targetCount < currentLen) {
        const removedCourts = courts.value.slice(targetCount)
        const hasUnsaved = removedCourts.some((c) => c.status === '已結束' && !c.isSaved)
        const hasActive = removedCourts.some((c) => c.status === '進行中')
        if (hasUnsaved || hasActive) {
          if (!confirm('⚠️ 部分即將移除的場地目前「進行中」或「已結束尚未存檔」，確定要減少嗎？')) return
        }
        courts.value = courts.value.slice(0, targetCount)
        if (!courts.value.some((c) => c.courtId === targetCourtIdForDispatch.value)) {
          targetCourtIdForDispatch.value = courts.value[0]?.courtId || 'court_1'
        }
      } else {
        for (let i = currentLen + 1; i <= targetCount; i++) {
          const addedCourt = createEmptyCourt(i)
          courts.value.push(addedCourt)
          if (connection && connection.state === signalR.HubConnectionState.Connected) {
            try {
              await connection.invoke('JoinCourt', addedCourt.courtId)
              await broadcastCourtUpdate(addedCourt, { silentNoConnection: true })
            } catch (err) {
              console.error(`加入 ${addedCourt.courtId} 失敗:`, err)
            }
          }
        }
      }

      courtCount.value = targetCount
      safeStorageSet(STORAGE_COURT_COUNT_KEY, String(targetCount))
      nextAutoMatchId.value = computeNextMatchId()
}

const clearAllGroups = async () => {
      if (!confirm('⚠️ 確定要清空各場地人員、裁判與目前場地資料（matches）嗎？歷史紀錄會完整保留。')) return

      try {
        const res = await fetch(`${apiBaseUrl}/api/matches/clear-courts`, { method: 'DELETE' })
        if (!res.ok) throw new Error(await res.text() || `HTTP ${res.status}`)

        waitingMatches.value = []
        isClearedBefore.value = true
        safeStorageSet(STORAGE_CLEARED_KEY, 'true')

        for (const court of courts.value) {
          court.matchId = 'match_00'
          court.assignedAdmin = '尚未指派'
          court.teamA = ''
          court.teamB = ''
          court.teamAEntryId = null
          court.teamBEntryId = null
          court.scoreA = 0
          court.scoreB = 0
          court.setA = 0
          court.setB = 0
          court.currentSet = 1
          court.server = 'A'
          court.status = '準備中'
          court.elapsedSeconds = 0
          court.isSwapped = false
          court.isSaved = false
          court.isReadyForReferee = false
          await broadcastCourtUpdate(court, { silentNoConnection: true })
        }

        nextAutoMatchId.value = 'match_01'
        alert('✅ 已清空各場地人員與狀態（matches）！')
      } catch (e) {
        console.error('清空各場地資料失敗', e)
        alert(`❌ 清空失敗：${e.message || '請檢查後端連線！'}`)
      }
}

const handleTeamNameBlur = async (court) => {
      court.isReadyForReferee = false
      await broadcastCourtUpdate(court)
}

const saveMatchRecord = async (court) => {
      let winner = '平手'
      if (court.setA > court.setB) winner = court.teamA
      else if (court.setB > court.setA) winner = court.teamB
      else if (court.scoreA > court.scoreB) winner = court.teamA
      else if (court.scoreB > court.scoreA) winner = court.teamB

      const now = new Date()
      const timeString = `${now.getFullYear()}/${String(now.getMonth() + 1).padStart(2, '0')}/${String(now.getDate()).padStart(2, '0')} ${String(now.getHours()).padStart(2, '0')}:${String(now.getMinutes()).padStart(2, '0')}`

      const record = {
        recordId: Date.now(),
        matchId: court.matchId,
        courtId: court.courtId,
        courtName: court.name,
        eventCategory: court.eventCategory || '',
        stageCode: resolveMatchStageCode(court),
        round: court.round || '預賽 / 小組賽',
        assignedAdmin: court.assignedAdmin,
        teamA: court.teamA,
        teamB: court.teamB,
        scoreA: court.scoreA,
        scoreB: court.scoreB,
        setA: court.setA,
        setB: court.setB,
        winner,
        duration: formatTime(court.elapsedSeconds),
        logType: 'FINISHED_RECORD',
        status: court.status,
        savedAt: timeString
      }

      try {
        const res = await fetch(`${apiBaseUrl}/api/matches/history`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(record)
        })
        if (!res.ok) throw new Error(`HTTP ${res.status}`)
        await loadHistoryFromDb()
        await refreshNextMatchIdFromDb()
        court.isSaved = true
        alert(`✅ 比賽紀錄已存入資料庫！勝方：${winner}`)
      } catch (e) {
        console.error('儲存歷史紀錄失敗', e)
        alert('❌ 儲存歷史紀錄失敗，請檢查後端連線！')
      }
}

const deleteHistoryRecord = async (recordId) => {
      if (!confirm('確定要刪除這筆比賽紀錄嗎？')) return
      try {
        const res = await fetch(`${apiBaseUrl}/api/matches/history/${recordId}`, { method: 'DELETE' })
        if (!res.ok) throw new Error(`HTTP ${res.status}`)
        matchHistory.value = matchHistory.value.filter((r) => r.recordId !== recordId)
        await refreshNextMatchIdFromDb()
      } catch (e) {
        console.error('刪除歷史紀錄失敗', e)
        alert('❌ 刪除失敗，請稍後再試')
      }
}

const clearAllHistory = async () => {
      if (!confirm('⚠️ 確定要清空「所有」歷史比賽紀錄嗎？')) return
      try {
        const res = await fetch(`${apiBaseUrl}/api/matches/history`, { method: 'DELETE' })
        if (!res.ok) throw new Error(`HTTP ${res.status}`)
        matchHistory.value = []
        await refreshNextMatchIdFromDb()
      } catch (e) {
        console.error('清空歷史紀錄失敗', e)
        alert('❌ 清空失敗，請稍後再試')
      }
}

const addNewAdmin = () => {
      if (!newAdminName.value.trim()) {
        alert('請輸入裁判姓名！')
        return
      }
      availableAdmins.value.push(newAdminName.value.trim())
      newAdminName.value = ''
}

const removeAdmin = (index) => {
      availableAdmins.value.splice(index, 1)
}

const removeWaitingMatch = (index) => {
      waitingMatches.value.splice(index, 1)
      nextAutoMatchId.value = computeNextMatchId()
}

const assignMatchToCourt = async (court, waitingMatch) => {
      if (court.status === '已結束' && !court.isSaved) {
        if (!confirm(`⚠️ ${court.name} 的上一場比賽尚未儲存紀錄！確定要覆蓋嗎？`)) return
      }

      court.matchId = waitingMatch.id
      court.eventCategory = waitingMatch.eventCategory || '男子單打'
      court.round = waitingMatch.round || '預賽 / 小組賽'
      court.teamA = waitingMatch.teamA
      court.teamB = waitingMatch.teamB
      court.teamAEntryId = waitingMatch.teamAEntryId ?? null
      court.teamBEntryId = waitingMatch.teamBEntryId ?? null
      court.scoreA = 0
      court.scoreB = 0
      court.setA = 0
      court.setB = 0
      court.currentSet = 1
      court.server = 'A'
      court.status = '準備中'
      court.elapsedSeconds = 0
      court.isSwapped = false
      court.isSaved = false
      court.isReadyForReferee = false

      waitingMatches.value = waitingMatches.value.filter((m) => m.id !== waitingMatch.id)
      await broadcastCourtUpdate(court, { silentNoConnection: true })
      nextAutoMatchId.value = computeNextMatchId()

      showDispatchToast(
        `✅ 已將「${court.teamA} VS ${court.teamB}」帶入${court.name}（${court.matchId}）`
      )
}

const confirmReadyForReferee = async (court) => {
      const nameA = (court.teamA || '').trim()
      const nameB = (court.teamB || '').trim()
      if (!nameA || !nameB || nameA === '尚未設定隊伍 A' || nameB === '尚未設定隊伍 B') {
        alert('請先完整設定 A 隊與 B 隊選手名稱！')
        return
      }

      court.teamA = nameA
      court.teamB = nameB
      if (court.status === '已結束') {
        court.scoreA = 0
        court.scoreB = 0
        court.setA = 0
        court.setB = 0
        court.currentSet = 1
        court.elapsedSeconds = 0
        court.isSwapped = false
        court.isSaved = false
      }
      court.status = '準備中'
      court.isReadyForReferee = true

      await broadcastCourtUpdate(court)
      alert(`📣 已通知 ${court.name} 裁判端！`)
}

const formatShortCourtLabel = (court, idx) => {
      const parts = String(court?.name || '').split(' ')
      const shortName = parts.length >= 2 ? `${parts[0]}${parts[1]}` : (court?.name || `場地${idx + 1}`)
      return `C${idx + 1}（${shortName}）`
}
</script>

<template>
    <div class="manager-container">
        <header class="header">
            <h1>📋 大會賽程點單與報名管理中心</h1>
            <p>統整場地調度、分組抽籤、對外分享連結與裁判完賽回報入口</p>
        </header>

        <div class="top-toolbar">
            <div class="toolbar-item">
                <label for="court-count-select"><strong>🏟️ 場地數量：</strong></label>
                <select id="court-count-select"
                        :value="courtCount"
                        @change="updateCourtCount($event.target.value)"
                        class="toolbar-select">
                    <option v-for="n in 8" :key="n" :value="n">{{ n }} 個場地</option>
                </select>
            </div>

            <div class="toolbar-actions">
                <button @click="goToDrawSettings" class="btn-draw-settings" type="button">
                    ⚙️ 賽程分組與抽籤設定
                </button>
                <button @click="goToRegistrationHome" class="btn-registration-home" type="button">
                    📝 報名首頁 ↗
                </button>
                <button @click="clearAllGroups" class="btn-clear-groups" type="button">
                    🗑️ 清空各場地總覽
                </button>
            </div>
        </div>

        <section class="qr-share-section">
            <div class="section-toggle-header" @click="isQrSectionExpanded = !isQrSectionExpanded">
                <div class="section-title-group">
                    <h2>📱 觀眾看板、裁判計分與完賽回報入口</h2>
                    <span class="collapse-hint">
                        {{ isQrSectionExpanded ? '已展開' : '已收折（點擊展開複製連結或掃 QR Code）' }}
                    </span>
                </div>

                <div class="header-right-controls" @click.stop>
                    <div v-if="isQrSectionExpanded" class="origin-editor">
                        <label for="base-origin-input">網域 / 區網 IP：</label>
                        <input id="base-origin-input"
                               v-model="customBaseOrigin"
                               type="text"
                               class="input-field origin-input"
                               placeholder="http://192.168.1.105:5173" />
                    </div>
                    <button type="button"
                            class="btn-collapse-toggle"
                            @click="isQrSectionExpanded = !isQrSectionExpanded">
                        {{ isQrSectionExpanded ? '▲ 收折' : '▼ 展開' }}
                    </button>
                </div>
            </div>

            <div v-if="isQrSectionExpanded" class="qr-cards-grid section-body-mt">
                <div class="qr-card">
                    <div class="qr-card-top">
                        <div>
                            <h3>📺 觀眾端看板</h3>
                            <p class="qr-desc">觀眾可自行切換場地</p>
                        </div>
                        <span class="qr-badge board-badge">/board</span>
                    </div>
                    <div class="qr-body">
                        <canvas ref="boardQrCanvas" class="qr-canvas"></canvas>
                        <div class="qr-link-box">
                            <input :value="boardUrl" readonly type="text" class="input-field qr-url-input" />
                            <div class="qr-btn-row">
                                <button @click="copyLink('board', boardUrl)" class="btn-primary" type="button">
                                    {{ copiedTarget === 'board' ? '✅ 已複製' : '📋 複製' }}
                                </button>
                                <a :href="boardUrl" target="_blank" rel="noopener noreferrer" class="btn-open-link">↗ 開啟</a>
                            </div>
                        </div>
                    </div>
                </div>

                <div class="qr-card">
                    <div class="qr-card-top">
                        <div>
                            <h3>🏸 裁判計分端</h3>
                            <p class="qr-desc">逐球加減分與即時同步</p>
                        </div>
                        <span class="qr-badge admin-badge">/admin</span>
                    </div>
                    <div class="qr-body">
                        <canvas ref="adminQrCanvas" class="qr-canvas"></canvas>
                        <div class="qr-link-box">
                            <input :value="adminUrl" readonly type="text" class="input-field qr-url-input" />
                            <div class="qr-btn-row">
                                <button @click="copyLink('admin', adminUrl)" class="btn-primary" type="button">
                                    {{ copiedTarget === 'admin' ? '✅ 已複製' : '📋 複製' }}
                                </button>
                                <a :href="adminUrl" target="_blank" rel="noopener noreferrer" class="btn-open-link">↗ 開啟</a>
                            </div>
                        </div>
                    </div>
                </div>

                <div class="qr-card">
                    <div class="qr-card-top">
                        <div>
                            <h3>📝 裁判完賽回報</h3>
                            <p class="qr-desc">完賽直接回報結果給大會</p>
                        </div>
                        <span class="qr-badge report-badge">/report</span>
                    </div>
                    <div class="qr-body">
                        <canvas ref="reportQrCanvas" class="qr-canvas"></canvas>
                        <div class="qr-link-box">
                            <input :value="reportUrl" readonly type="text" class="input-field qr-url-input" />
                            <div class="qr-btn-row">
                                <button @click="copyLink('report', reportUrl)" class="btn-primary" type="button">
                                    {{ copiedTarget === 'report' ? '✅ 已複製' : '📋 複製' }}
                                </button>
                                <a :href="reportUrl" target="_blank" rel="noopener noreferrer" class="btn-open-link">↗ 開啟</a>
                            </div>
                        </div>
                    </div>
                </div>
            </div>
        </section>

        <section class="registration-section">
            <div class="section-toggle-header" @click="isRegistrationSectionExpanded = !isRegistrationSectionExpanded">
                <div class="section-title-group">
                    <h2>📝 賽程分組與組別名單帶入區</h2>
                    <span class="collapse-hint">目前組別：{{ selectedEventTab }}</span>
                </div>
                <button type="button"
                        class="btn-collapse-toggle"
                        @click.stop="isRegistrationSectionExpanded = !isRegistrationSectionExpanded">
                    {{ isRegistrationSectionExpanded ? '▲ 收折' : '▼ 展開' }}
                </button>
            </div>

            <div v-if="isRegistrationSectionExpanded" class="reg-grid-db">
                <div class="reg-card">
                    <h3>👤 裁判名單管理</h3>
                    <div class="form-row">
                        <input v-model="newAdminName"
                               placeholder="例如：裁判 E (王大明)"
                               class="input-field"
                               type="text"
                               @keyup.enter="addNewAdmin" />
                        <button @click="addNewAdmin" class="btn-primary" type="button">新增</button>
                    </div>
                    <div class="current-list-preview">
                        <span class="preview-title">現有裁判清單：</span>
                        <div class="admin-chips">
                            <span v-for="(admin, index) in availableAdmins" :key="admin" class="chip">
                                {{ admin }}
                                <button @click="removeAdmin(index)" class="btn-delete-chip" title="刪除裁判" type="button">×</button>
                            </span>
                        </div>
                    </div>
                </div>

                <div class="reg-card">
                    <div class="db-reg-header">
                        <div>
                            <h3>🎯 組別賽程與名單（{{ selectedEventTab }}）</h3>
                            <p class="db-reg-sub">切換循環賽／複賽對戰並帶入目標場地</p>
                        </div>
                        <div class="header-mini-actions">
                            <button @click="goToDrawSettings" class="btn-draw-mini" type="button">🎲 抽籤設定</button>
                            <button @click="isTimetableOpen = true" class="btn-timetable-mini" type="button">📅 時間表</button>
                            <button @click="loadDrawConfigs(); loadRegisteredEntriesFromDb(); loadRegistrationsRoster(); loadHistoryFromDb()"
                                    :disabled="isLoadingEntries"
                                    class="btn-refresh-db"
                                    type="button">
                                {{ isLoadingEntries ? '⏳ 讀取中...' : '🔄 重新整理' }}
                            </button>
                        </div>
                    </div>

                    <div class="category-tabs">
                        <button v-for="tab in eventTabs"
                                :key="tab"
                                type="button"
                                class="category-tab-btn"
                                :class="{ active: selectedEventTab === tab }"
                                @click="handleSelectEventTab(tab)">
                            <span>{{ tab }}</span>
                            <span class="tab-count">{{ getCategoryEntryCount(tab) }} 隊</span>
                            <span v-if="hasCategoryDraw(tab)" class="drawn-badge">已抽籤</span>
                        </button>
                    </div>

                    <div class="sub-mode-bar">
                        <div class="mode-switch-group">
                            <button type="button"
                                    class="mode-btn"
                                    :class="{ active: stageTab === 'prelim' }"
                                    @click="stageTab = 'prelim'">
                                🔄 循環賽（{{ currentCategoryDraw?.matches?.length || 0 }} 場）
                            </button>
                            <button type="button"
                                    class="mode-btn"
                                    :class="{ active: stageTab === 'knockout' }"
                                    @click="stageTab = 'knockout'">
                                🏅 複賽對戰
                            </button>
                        </div>
                    </div>

                    <div class="dispatch-control-bar">
                        <div class="dispatch-field">
                            <label>目標場地：</label>
                            <select v-model="targetCourtIdForDispatch" class="input-field compact-select">
                                <option v-for="(court, idx) in courts" :key="court.courtId" :value="court.courtId">
                                    {{ formatShortCourtLabel(court, idx) }}
                                </option>
                            </select>
                        </div>

                        <div v-if="stageTab === 'prelim'" class="dispatch-field search-field">
                            <input v-model="entrySearchKeyword"
                                   type="text"
                                   class="input-field compact-input"
                                   placeholder="🔍 搜尋隊伍 / 分組..." />
                        </div>
                    </div>

                    <template v-if="stageTab === 'prelim'">
                        <div v-if="!currentCategoryDraw" class="db-empty-box">
                            「{{ selectedEventTab }}」尚未設定循環賽分組與抽籤。
                        </div>
                        <template v-else>
                            <div class="mini-pools-strip">
                                <button v-for="pool in currentCategoryDraw.pools"
                                        :key="pool.poolId"
                                        type="button"
                                        class="mini-pool-box"
                                        :class="{ active: selectedPoolFilter === pool.poolId }"
                                        @click="togglePoolFilter(pool.poolId)">
                                    <div class="mini-pool-head">
                                        <span>{{ pool.poolName }}</span>
                                        <span class="mini-pool-count">
                                            {{ selectedPoolFilter === pool.poolId ? '已篩選' : `${pool.teams.length} 隊` }}
                                        </span>
                                    </div>
                                    <div class="mini-pool-names">
                                        {{ pool.teams.map(t => t.displayTeamName || t.name).join('、') }}
                                    </div>
                                </button>
                            </div>

                            <div v-if="filteredDrawnMatches.length === 0" class="db-empty-box">
                                找不到符合條件的預賽對戰場次。
                            </div>
                            <div v-else class="registered-entries-list">
                                <div v-for="(m, idx) in filteredDrawnMatches"
                                     :key="m.drawMatchId"
                                     class="entry-row-card"
                                     :class="{ 'is-finished-card': isDrawnMatchFinished(m, 'PRELIM') }">
                                    <div class="entry-info">
                                        <div class="entry-title-line">
                                            <span class="entry-cat-badge">{{ m.poolName }}</span>
                                            <span class="entry-team-name">{{ m.teamA }} <span class="vs">VS</span> {{ m.teamB }}</span>
                                        </div>
                                        <div class="entry-meta-line">
                                            <span>#{{ idx + 1 }} ・{{ m.round }}</span>
                                            <span v-if="isDrawnMatchFinished(m, 'PRELIM')" class="entry-finished-note">🔒 已完賽</span>
                                        </div>
                                    </div>
                                    <div class="entry-actions">
                                        <button @click="dispatchDrawnMatchToCourt(m, null, 'PRELIM')"
                                                :disabled="isDrawnMatchFinished(m, 'PRELIM')"
                                                class="btn-dispatch-pair"
                                                type="button">
                                            {{ isDrawnMatchFinished(m, 'PRELIM') ? '🔒 已鎖定' : '⚡ 帶入目標場地' }}
                                        </button>
                                        <button @click="addDrawnMatchToWaitingQueue(m, 'PRELIM')"
                                                :disabled="isDrawnMatchFinished(m, 'PRELIM')"
                                                class="btn-queue-mini"
                                                type="button">
                                            +等待區
                                        </button>
                                    </div>
                                </div>
                            </div>
                        </template>
                    </template>

                    <template v-else>
                        <div v-if="poolStandingsByCategory.length === 0" class="db-empty-box">
                            「{{ selectedEventTab }}」尚無預賽分組資料。
                        </div>
                        <template v-else>
                            <div class="knockout-toolbar">
                                <div class="rule-summary-tags">
                                    <span class="rule-chip">晉級配額：<strong>{{ activePlayoffRule.totalConfiguredQuota }} 隊</strong></span>
                                    <span class="rule-chip mode-chip">配對：<strong>{{ activePlayoffRule.placementModeLabel }}</strong></span>
                                </div>
                                <button @click="generatePlayoffDraw" :disabled="isGeneratingPlayoff" class="btn-draw-playoff" type="button">
                                    {{ isGeneratingPlayoff ? '⏳ 產生中...' : '🎲 依勾選產生複賽' }}
                                </button>
                            </div>

                            <div class="standings-grid">
                                <div v-for="group in poolStandingsByCategory" :key="group.poolId" class="standings-card">
                                    <div class="standings-title">
                                        <span>{{ group.poolName }}</span>
                                        <span class="quota-hint">取 {{ group.advanceQuota }} 隊</span>
                                    </div>
                                    <table class="mini-standings-table">
                                        <thead>
                                            <tr>
                                                <th>選</th>
                                                <th>名次</th>
                                                <th>隊伍</th>
                                                <th>勝-負</th>
                                                <th>局差</th>
                                                <th>分差</th>
                                            </tr>
                                        </thead>
                                        <tbody>
                                            <tr v-for="row in group.rows"
                                                :key="row.teamName"
                                                :class="{ 'quota-highlight-row': row.isConfiguredAdvancer }">
                                                <td><input type="checkbox" :value="row.teamName" v-model="selectedPlayoffTeams" /></td>
                                                <td>#{{ row.rank }}</td>
                                                <td class="team-bold">{{ row.teamName }}</td>
                                                <td>{{ row.wins }}W-{{ row.losses }}L</td>
                                                <td>{{ row.setDiff >= 0 ? `+${row.setDiff}` : row.setDiff }}</td>
                                                <td>{{ row.pointDiff >= 0 ? `+${row.pointDiff}` : row.pointDiff }}</td>
                                            </tr>
                                        </tbody>
                                    </table>
                                </div>
                            </div>

                            <div v-if="currentPlayoffMatches.length > 0" class="registered-entries-list">
                                <div v-for="(pm, pIdx) in currentPlayoffMatches"
                                     :key="pm.playoffMatchId"
                                     class="entry-row-card"
                                     :class="{ 'is-finished-card': isDrawnMatchFinished(pm, 'PLAYOFF') }">
                                    <div class="entry-info">
                                        <div class="entry-title-line">
                                            <span class="entry-cat-badge playoff-badge">{{ pm.poolName || `複賽${pIdx + 1}` }}</span>
                                            <span class="entry-team-name">{{ pm.teamA }} <span class="vs">VS</span> {{ pm.teamB }}</span>
                                        </div>
                                        <div class="entry-meta-line">{{ pm.poolName || `複賽${pIdx + 1}` }}</div>
                                    </div>
                                    <div class="entry-actions">
                                        <button @click="dispatchDrawnMatchToCourt(pm, null, 'PLAYOFF')"
                                                :disabled="isDrawnMatchFinished(pm, 'PLAYOFF')"
                                                class="btn-dispatch-pair"
                                                type="button">
                                            {{ isDrawnMatchFinished(pm, 'PLAYOFF') ? '🔒 已鎖定' : '⚡ 帶入目標場地' }}
                                        </button>
                                    </div>
                                </div>
                            </div>
                        </template>
                    </template>
                </div>
            </div>
        </section>

        <div class="manager-layout">
            <section class="queue-section">
                <div class="section-toggle-header" @click="isQueueSectionExpanded = !isQueueSectionExpanded">
                    <div class="section-title-group">
                        <h2>📥 等待區</h2>
                        <span class="collapse-hint">{{ waitingMatches.length }} 場</span>
                    </div>
                    <button type="button" class="btn-collapse-toggle" @click.stop="isQueueSectionExpanded = !isQueueSectionExpanded">
                        {{ isQueueSectionExpanded ? '▲ 收折' : '▼ 展開' }}
                    </button>
                </div>

                <div v-if="isQueueSectionExpanded" class="section-body-mt">
                    <div v-if="waitingMatches.length === 0" class="empty-queue">目前無待排場次</div>
                    <div v-for="(match, index) in waitingMatches" :key="match.id" class="queue-card">
                        <div class="queue-card-header">
                            <span class="match-meta">{{ match.id }} · {{ match.round }}</span>
                            <button @click="removeWaitingMatch(index)" class="btn-delete-match" type="button">刪除</button>
                        </div>
                        <div class="match-vs">{{ match.teamA }} <span class="vs">VS</span> {{ match.teamB }}</div>
                        <div class="btn-group">
                            <button v-for="(court, idx) in courts"
                                    :key="court.courtId"
                                    @click="assignMatchToCourt(court, match)"
                                    class="btn-assign"
                                    type="button">
                                C{{ idx + 1 }}
                            </button>
                        </div>
                    </div>
                </div>
            </section>

            <section class="courts-section">
                <div class="section-toggle-header" @click="isCourtsSectionExpanded = !isCourtsSectionExpanded">
                    <div class="section-title-group">
                        <h2>🏟️ 各場地運作與裁判指派總覽</h2>
                        <span class="collapse-hint">{{ courts.length }} 場</span>
                    </div>
                    <button type="button" class="btn-collapse-toggle" @click.stop="isCourtsSectionExpanded = !isCourtsSectionExpanded">
                        {{ isCourtsSectionExpanded ? '▲ 收折' : '▼ 展開' }}
                    </button>
                </div>

                <div v-if="isCourtsSectionExpanded" class="courts-grid section-body-mt">
                    <div v-for="court in courts"
                         :key="court.courtId"
                         class="court-card"
                         :class="{ 'card-finished': court.status === '已結束' }">
                        <div class="court-header">
                            <span class="court-title">{{ court.name }}</span>
                            <div class="header-right">
                                <span class="event-pill">{{ court.eventCategory }} · {{ court.round }}</span>
                                <span class="court-timer">⏱️ {{ formatTime(court.elapsedSeconds) }}</span>
                                <span class="badge">{{ court.matchId }}</span>
                            </div>
                        </div>

                        <div class="admin-assign-box">
                            <label>執法裁判：</label>
                            <select v-model="court.assignedAdmin" @change="broadcastCourtUpdate(court)" class="admin-select">
                                <option value="尚未指派">-- 尚未指派裁判 --</option>
                                <option v-for="admin in availableAdmins" :key="admin" :value="admin">{{ admin }}</option>
                            </select>
                        </div>

                        <div class="teams-edit-area">
                            <div class="team-input-group">
                                <label>A隊：</label>
                                <input v-model="court.teamA"
                                       placeholder="尚未設定 A隊"
                                       @input="court.isReadyForReferee = false"
                                       @blur="handleTeamNameBlur(court)"
                                       class="input-field"
                                       type="text" />
                                <span class="set-badge">{{ court.setA }} 局</span>
                                <span class="score-display">{{ court.scoreA }} 分</span>
                            </div>
                            <div class="team-input-group">
                                <label>B隊：</label>
                                <input v-model="court.teamB"
                                       placeholder="尚未設定 B隊"
                                       @input="court.isReadyForReferee = false"
                                       @blur="handleTeamNameBlur(court)"
                                       class="input-field"
                                       type="text" />
                                <span class="set-badge">{{ court.setB }} 局</span>
                                <span class="score-display">{{ court.scoreB }} 分</span>
                            </div>
                        </div>

                        <div class="court-ready-bar">
                            <button @click="confirmReadyForReferee(court)" class="btn-ready-referee" type="button">
                                📣 通知裁判開始
                            </button>
                            <span v-if="court.isReadyForReferee && court.status === '準備中'" class="ready-badge">✅ 已通知</span>
                        </div>

                        <div class="court-footer">
                            <div class="footer-left">
                                <span>第 {{ court.currentSet }} 局</span>
                                <span class="status-live" :class="court.status">{{ court.status }}</span>
                            </div>
                            <div class="footer-right" v-if="court.status === '已結束'">
                                <button v-if="!court.isSaved" @click="saveMatchRecord(court)" class="btn-save-record" type="button">
                                    💾 儲存紀錄
                                </button>
                                <span v-else class="saved-badge">✅ 已存檔</span>
                            </div>
                        </div>
                    </div>
                </div>
            </section>
        </div>

        <section class="history-section">
            <div class="history-header section-toggle-header" @click="isHistorySectionExpanded = !isHistorySectionExpanded">
                <div class="section-title-group">
                    <h2>🏆 已完賽歷史紀錄庫 ({{ matchHistory.length }} 筆)</h2>
                </div>

                <div class="history-controls" @click.stop>
                    <input v-if="isHistorySectionExpanded"
                           v-model="searchQuery"
                           type="text"
                           placeholder="🔍 搜尋選手、裁判、輪次或 match_id..."
                           class="search-input" />
                    <button v-if="isHistorySectionExpanded && matchHistory.length > 0"
                            @click="clearAllHistory"
                            class="btn-clear-all"
                            type="button">
                        清空全部
                    </button>
                    <button type="button"
                            class="btn-collapse-toggle"
                            @click="isHistorySectionExpanded = !isHistorySectionExpanded">
                        {{ isHistorySectionExpanded ? '▲ 收折' : '▼ 展開' }}
                    </button>
                </div>
            </div>

            <template v-if="isHistorySectionExpanded">
                <div class="history-filter-bar">
                    <div class="history-filter-item">
                        <label for="history-cat-select">組別</label>
                        <select id="history-cat-select" v-model="historyCategoryFilter" class="filter-select">
                            <option value="ALL">全部組別</option>
                            <option v-for="cat in historyCategoryOptions" :key="cat" :value="cat">{{ cat }}</option>
                        </select>
                    </div>

                    <div class="history-filter-item">
                        <label for="history-gender-select">性別</label>
                        <select id="history-gender-select" v-model="historyGenderFilter" class="filter-select">
                            <option value="ALL">全部性別</option>
                            <option value="男">男</option>
                            <option value="女">女</option>
                        </select>
                    </div>

                    <div class="history-filter-item">
                        <label for="history-stage-select">階段</label>
                        <select id="history-stage-select" v-model="historyStageFilter" class="filter-select">
                            <option value="ALL">全部（初賽＋複賽）</option>
                            <option value="PRELIM">初賽 / 預賽</option>
                            <option value="PLAYOFF">複賽 / 淘汰</option>
                        </select>
                    </div>

                    <div class="history-filter-summary">
                        <span class="filter-chip">符合 {{ historyFilterStats.total }} 筆</span>
                        <span class="filter-chip prelim">初賽 {{ historyFilterStats.prelim }}</span>
                        <span class="filter-chip playoff">複賽 {{ historyFilterStats.playoff }}</span>
                        <button type="button" class="btn-reset-filter" @click="resetHistoryFilters">清除篩選</button>
                    </div>
                </div>

                <div v-if="filteredHistory.length === 0" class="empty-history">目前尚無符合的歷史紀錄。</div>
                <div v-else class="table-responsive">
                    <table class="history-table">
                        <thead>
                            <tr>
                                <th>時間</th>
                                <th>組別 / 階段</th>
                                <th>賽事 / 場地</th>
                                <th>對戰</th>
                                <th>局數 / 末局</th>
                                <th>勝方</th>
                                <th>耗時</th>
                                <th>裁判</th>
                                <th>操作</th>
                            </tr>
                        </thead>
                        <tbody>
                            <tr v-for="record in filteredHistory" :key="record._key">
                                <td class="time-col">{{ record.savedAt }}</td>
                                <td class="stage-col">
                                    <div class="cat-label">{{ record.eventCategory || '未分類' }}</div>
                                    <span class="stage-badge" :class="record._stageMeta.code === 'PLAYOFF' ? 'playoff' : 'prelim'">
                                        {{ record._stageMeta.label }}
                                    </span>
                                    <div class="round-sub">{{ record._stageMeta.roundText }}</div>
                                </td>
                                <td>
                                    <span class="badge">{{ record.matchId }}</span>
                                    <div class="court-sub">{{ String(record.courtName || '').split(' ')[0] }}</div>
                                </td>
                                <td class="teams-col">
                                    <span :class="{ 'winner-text': record.winner === record.teamA }">{{ record.teamA }}</span>
                                    <span class="vs-small">VS</span>
                                    <span :class="{ 'winner-text': record.winner === record.teamB }">{{ record.teamB }}</span>
                                </td>
                                <td>
                                    <div class="set-score">{{ record.setA }} : {{ record.setB }} 局</div>
                                    <div class="point-score">末局 {{ record.scoreA }} : {{ record.scoreB }}</div>
                                </td>
                                <td><span class="winner-badge">👑 {{ record.winner }}</span></td>
                                <td class="duration-col">{{ record.duration }}</td>
                                <td class="admin-col">{{ record.assignedAdmin }}</td>
                                <td>
                                    <button @click="deleteHistoryRecord(record.recordId)" class="btn-delete-row" type="button">刪除</button>
                                </td>
                            </tr>
                        </tbody>
                    </table>
                </div>
            </template>
        </section>

        <ScheduleTimetableModal :open="isTimetableOpen"
                                :draw-configs="drawConfigsByCategory"
                                :default-court-count="courtCount"
                                :allow-dispatch="true"
                                :read-only-schedule="true"
                                :sync-nonce="timetableSyncNonce"
                                :courts="courts"
                                :match-history="matchHistory"
                                @close="isTimetableOpen = false"
                                @dispatch-to-court="handleTimetableDispatchToCourt"
                                @add-to-queue="addDrawnMatchToWaitingQueue" />

        <Teleport to="body">
            <Transition name="toast-fade">
                <div v-if="dispatchToast" class="dispatch-toast" role="status" aria-live="polite">
                    {{ dispatchToast }}
                </div>
            </Transition>
        </Teleport>
    </div>
</template>

<style scoped>
    .manager-container {
        max-width: 1280px;
        margin: 20px auto;
        padding: 22px;
        background: #f1f5f9;
        border-radius: 16px;
        font-family: system-ui, -apple-system, sans-serif;
    }

    .header {
        text-align: center;
        margin-bottom: 16px;
    }

        .header h1 {
            margin: 0 0 6px;
            color: #0f172a;
        }

        .header p {
            margin: 0;
            color: #64748b;
            font-size: 14px;
        }

    .top-toolbar {
        background: #fff;
        padding: 12px 18px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0,0,0,0.05);
        margin-bottom: 18px;
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 10px;
    }

    .toolbar-item {
        display: flex;
        align-items: center;
        gap: 8px;
    }

    .toolbar-select {
        padding: 6px 12px;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        font-weight: bold;
        background: #f8fafc;
    }

    .toolbar-actions {
        display: flex;
        gap: 8px;
        flex-wrap: wrap;
    }

    .btn-draw-settings {
        background: #7c3aed;
        color: #fff;
        border: none;
        padding: 8px 14px;
        border-radius: 8px;
        font-size: 13px;
        font-weight: bold;
        cursor: pointer;
    }

    .btn-registration-home {
        background: #2563eb;
        color: #fff;
        border: none;
        padding: 8px 14px;
        border-radius: 8px;
        font-size: 13px;
        font-weight: bold;
        cursor: pointer;
    }

    .btn-clear-groups {
        background: #ef4444;
        color: #fff;
        border: none;
        padding: 8px 14px;
        border-radius: 8px;
        font-size: 13px;
        font-weight: bold;
        cursor: pointer;
    }

    .qr-share-section, .registration-section, .queue-section, .courts-section, .history-section {
        background: #fff;
        padding: 16px 20px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0,0,0,0.05);
        margin-bottom: 20px;
    }

    .section-toggle-header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 10px;
        cursor: pointer;
        user-select: none;
    }

        .section-toggle-header h2 {
            margin: 0;
            font-size: 17px;
            color: #1e293b;
        }

    .section-title-group {
        display: flex;
        align-items: center;
        gap: 10px;
        flex-wrap: wrap;
    }

    .collapse-hint {
        font-size: 12px;
        color: #64748b;
        background: #f1f5f9;
        padding: 3px 9px;
        border-radius: 999px;
    }

    .header-right-controls, .history-controls {
        display: flex;
        align-items: center;
        gap: 8px;
        flex-wrap: wrap;
    }

    .origin-editor {
        display: flex;
        align-items: center;
        gap: 6px;
        font-size: 12px;
        font-weight: bold;
    }

    .origin-input {
        width: 220px;
        font-family: monospace;
    }

    .btn-collapse-toggle {
        background: #f1f5f9;
        color: #334155;
        border: 1px solid #cbd5e1;
        padding: 5px 11px;
        border-radius: 7px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

    .section-body-mt {
        margin-top: 14px;
    }

    .qr-cards-grid {
        display: grid;
        grid-template-columns: repeat(3, minmax(0, 1fr));
        gap: 16px;
    }

    .qr-card {
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        border-radius: 12px;
        padding: 14px;
    }

    .qr-card-top {
        display: flex;
        justify-content: space-between;
        align-items: flex-start;
        margin-bottom: 10px;
    }

        .qr-card-top h3 {
            margin: 0 0 2px;
            font-size: 15px;
        }

    .qr-desc {
        margin: 0;
        font-size: 12px;
        color: #64748b;
    }

    .qr-badge {
        padding: 2px 7px;
        border-radius: 6px;
        font-size: 11px;
        font-family: monospace;
        font-weight: bold;
    }

    .board-badge {
        background: #e0f2fe;
        color: #0369a1;
    }

    .admin-badge {
        background: #dcfce7;
        color: #15803d;
    }

    .report-badge {
        background: #ccfbf1;
        color: #0f766e;
    }

    .qr-body {
        display: flex;
        gap: 12px;
        align-items: center;
    }

    .qr-canvas {
        width: 104px;
        height: 104px;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        background: #fff;
        flex-shrink: 0;
    }

    .qr-link-box {
        flex: 1;
        min-width: 0;
        display: flex;
        flex-direction: column;
        gap: 8px;
    }

    .qr-url-input {
        font-family: monospace;
        font-size: 12px;
    }

    .qr-btn-row {
        display: flex;
        gap: 6px;
    }

    .btn-open-link {
        display: inline-flex;
        align-items: center;
        background: #0f172a;
        color: #fff;
        text-decoration: none;
        padding: 6px 10px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
    }

    .reg-grid-db {
        display: grid;
        grid-template-columns: 1fr 2.3fr;
        gap: 18px;
        margin-top: 14px;
    }

    .reg-card {
        background: #f8fafc;
        padding: 14px;
        border-radius: 10px;
        border: 1px solid #e2e8f0;
    }

    .db-reg-header {
        display: flex;
        justify-content: space-between;
        align-items: flex-start;
        gap: 10px;
        flex-wrap: wrap;
        margin-bottom: 10px;
    }

    .db-reg-sub {
        margin: 2px 0 0;
        font-size: 12px;
        color: #64748b;
    }

    .header-mini-actions, .category-tabs, .mode-switch-group, .dispatch-control-bar, .entry-actions, .admin-chips {
        display: flex;
        gap: 6px;
        flex-wrap: wrap;
        margin-bottom: 8px;
    }

    .btn-draw-mini, .btn-timetable-mini, .btn-refresh-db {
        padding: 5px 10px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
        border: 1px solid #cbd5e1;
        background: #fff;
    }

    .category-tab-btn, .mode-btn {
        background: #fff;
        color: #475569;
        border: 1px solid #cbd5e1;
        padding: 5px 10px;
        border-radius: 999px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

        .category-tab-btn.active {
            background: #2563eb;
            color: #fff;
            border-color: #2563eb;
        }

    .mode-btn {
        border-radius: 6px;
    }

        .mode-btn.active {
            background: #0f172a;
            color: #fff;
            border-color: #0f172a;
        }

    .tab-count {
        margin-left: 4px;
        opacity: 0.85;
    }

    .drawn-badge {
        margin-left: 4px;
        background: #16a34a;
        color: #fff;
        padding: 1px 6px;
        border-radius: 999px;
        font-size: 10px;
    }

    .mini-pools-strip {
        display: grid;
        grid-template-columns: repeat(auto-fill, minmax(170px, 1fr));
        gap: 8px;
        margin-bottom: 10px;
    }

    .mini-pool-box {
        background: #fff;
        border: 1px solid #ddd6fe;
        border-radius: 8px;
        padding: 8px 10px;
        text-align: left;
        cursor: pointer;
    }

        .mini-pool-box.active {
            border: 2px solid #7c3aed;
            background: #f5f3ff;
        }

    .mini-pool-head {
        display: flex;
        justify-content: space-between;
        font-size: 12px;
        font-weight: bold;
        color: #5b21b6;
    }

    .mini-pool-names {
        font-size: 12px;
        color: #334155;
        margin-top: 3px;
    }

    .knockout-toolbar {
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 8px;
        background: #fff;
        border: 1px solid #e2e8f0;
        border-radius: 8px;
        padding: 8px 12px;
        margin-bottom: 10px;
    }

    .rule-summary-tags {
        display: flex;
        gap: 6px;
        flex-wrap: wrap;
        align-items: center;
    }

    .rule-chip {
        background: #f1f5f9;
        padding: 3px 9px;
        border-radius: 999px;
        font-size: 12px;
    }

    .btn-draw-playoff {
        background: #7c3aed;
        color: #fff;
        border: none;
        padding: 6px 12px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

    .standings-grid {
        display: grid;
        grid-template-columns: repeat(auto-fill, minmax(230px, 1fr));
        gap: 10px;
        margin-bottom: 10px;
    }

    .standings-card {
        background: #fff;
        border: 1px solid #e2e8f0;
        border-radius: 8px;
        padding: 10px;
    }

    .standings-title {
        display: flex;
        justify-content: space-between;
        font-size: 13px;
        font-weight: bold;
        margin-bottom: 6px;
    }

    .quota-hint {
        background: #ede9fe;
        color: #5b21b6;
        padding: 1px 6px;
        border-radius: 999px;
        font-size: 11px;
    }

    .mini-standings-table {
        width: 100%;
        border-collapse: collapse;
        font-size: 12px;
    }

        .mini-standings-table th, .mini-standings-table td {
            padding: 4px 3px;
            border-bottom: 1px solid #f1f5f9;
            text-align: left;
        }

    .quota-highlight-row {
        background: #faf5ff;
    }

    .team-bold {
        font-weight: bold;
    }

    .dispatch-field {
        display: flex;
        align-items: center;
        gap: 6px;
        font-size: 12px;
        font-weight: bold;
    }

        .dispatch-field.search-field {
            flex: 1;
            min-width: 160px;
        }

    .compact-select {
        width: auto;
        min-width: 130px;
    }

    .db-empty-box {
        background: #fff;
        border: 1px dashed #cbd5e1;
        border-radius: 8px;
        padding: 18px;
        text-align: center;
        color: #64748b;
        font-size: 13px;
    }

    .registered-entries-list {
        display: flex;
        flex-direction: column;
        gap: 8px;
        max-height: 300px;
        overflow-y: auto;
    }

    .entry-row-card {
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 8px;
        background: #fff;
        border: 1px solid #e2e8f0;
        border-radius: 8px;
        padding: 10px 12px;
    }

        .entry-row-card.is-finished-card {
            opacity: 0.7;
            background: #f1f5f9;
        }

    .entry-cat-badge {
        background: #ede9fe;
        color: #5b21b6;
        padding: 2px 7px;
        border-radius: 6px;
        font-size: 11px;
        font-weight: bold;
        margin-right: 6px;
    }

    .playoff-badge {
        background: #fef3c7;
        color: #b45309;
    }

    .entry-team-name {
        font-weight: bold;
        color: #0f172a;
    }

    .entry-meta-line {
        font-size: 12px;
        color: #64748b;
        margin-top: 2px;
    }

    .entry-finished-note {
        color: #64748b;
        margin-left: 6px;
        font-weight: 600;
    }

    .btn-dispatch-pair {
        background: #16a34a;
        color: #fff;
        border: none;
        padding: 5px 10px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

    .btn-queue-mini {
        background: #f1f5f9;
        color: #334155;
        border: 1px solid #cbd5e1;
        padding: 5px 8px;
        border-radius: 6px;
        font-size: 11px;
        font-weight: bold;
        cursor: pointer;
    }

    .form-row {
        display: flex;
        gap: 8px;
        margin-bottom: 10px;
    }

    .input-field {
        padding: 6px 10px;
        border: 1px solid #cbd5e1;
        border-radius: 6px;
        font-size: 13px;
        background: #fff;
        width: 100%;
        box-sizing: border-box;
    }

    .btn-primary {
        background: #3b82f6;
        color: #fff;
        border: none;
        padding: 6px 12px;
        border-radius: 6px;
        cursor: pointer;
        font-weight: bold;
        font-size: 12px;
        white-space: nowrap;
    }

    .preview-title {
        display: block;
        font-size: 12px;
        color: #64748b;
        font-weight: bold;
        margin-bottom: 6px;
    }

    .chip {
        background: #e2e8f0;
        color: #334155;
        padding: 3px 8px;
        border-radius: 6px;
        font-size: 12px;
        display: inline-flex;
        align-items: center;
        gap: 4px;
    }

    .btn-delete-chip {
        background: #ef4444;
        color: #fff;
        border: none;
        border-radius: 50%;
        width: 16px;
        height: 16px;
        font-size: 10px;
        cursor: pointer;
    }

    .manager-layout {
        display: grid;
        grid-template-columns: 1fr 2fr;
        gap: 20px;
        margin-bottom: 20px;
    }

    .queue-section {
        height: fit-content;
    }

    .empty-queue {
        text-align: center;
        color: #94a3b8;
        padding: 18px;
        font-size: 13px;
    }

    .queue-card {
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        border-radius: 8px;
        padding: 10px;
        margin-bottom: 10px;
    }

    .queue-card-header {
        display: flex;
        justify-content: space-between;
        font-size: 12px;
        color: #64748b;
        margin-bottom: 4px;
    }

    .match-vs {
        font-weight: bold;
        margin-bottom: 8px;
    }

    .vs {
        color: #ef4444;
        margin: 0 4px;
    }

    .vs-small {
        color: #94a3b8;
        margin: 0 4px;
        font-size: 11px;
    }

    .btn-group {
        display: flex;
        gap: 4px;
        flex-wrap: wrap;
    }

    .btn-assign {
        background: #3b82f6;
        color: #fff;
        border: none;
        padding: 5px 8px;
        border-radius: 6px;
        font-size: 12px;
        cursor: pointer;
        flex: 1 1 22%;
    }

    .courts-grid {
        display: flex;
        flex-direction: column;
        gap: 14px;
    }

    .court-card {
        background: #f8fafc;
        padding: 16px;
        border-radius: 12px;
        border-left: 5px solid #3b82f6;
    }

        .court-card.card-finished {
            border-left-color: #ef4444;
        }

    .court-header {
        display: flex;
        justify-content: space-between;
        flex-wrap: wrap;
        gap: 8px;
        margin-bottom: 10px;
        font-weight: bold;
    }

    .header-right {
        display: flex;
        gap: 8px;
        align-items: center;
        flex-wrap: wrap;
    }

    .event-pill {
        background: #ede9fe;
        color: #5b21b6;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 12px;
    }

    .court-timer {
        background: #e0f2fe;
        color: #0284c7;
        padding: 2px 6px;
        border-radius: 4px;
        font-size: 12px;
        font-family: monospace;
    }

    .badge {
        background: #e2e8f0;
        color: #475569;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 12px;
    }

    .admin-assign-box {
        display: flex;
        align-items: center;
        gap: 8px;
        margin-bottom: 10px;
        font-size: 13px;
        font-weight: bold;
    }

    .admin-select {
        flex: 1;
        padding: 5px 8px;
        border-radius: 6px;
        border: 1px solid #cbd5e1;
        background: #fff;
    }

    .teams-edit-area {
        display: flex;
        flex-direction: column;
        gap: 8px;
        margin-bottom: 10px;
    }

    .team-input-group {
        display: flex;
        align-items: center;
        gap: 8px;
    }

    .set-badge {
        background: #fef3c7;
        color: #b45309;
        padding: 2px 6px;
        border-radius: 4px;
        font-size: 12px;
        font-weight: bold;
        white-space: nowrap;
    }

    .score-display {
        width: 52px;
        text-align: right;
        font-weight: bold;
    }

    .court-ready-bar {
        display: flex;
        align-items: center;
        gap: 10px;
        margin-bottom: 10px;
    }

    .btn-ready-referee {
        background: #0ea5e9;
        color: #fff;
        border: none;
        padding: 6px 12px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

    .ready-badge {
        background: #e0f2fe;
        color: #0369a1;
        padding: 4px 10px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
    }

    .court-footer {
        display: flex;
        justify-content: space-between;
        align-items: center;
        border-top: 1px solid #e2e8f0;
        padding-top: 10px;
        font-size: 12px;
    }

    .footer-left {
        display: flex;
        align-items: center;
        gap: 10px;
    }

    .status-live {
        padding: 3px 8px;
        border-radius: 4px;
        font-weight: bold;
        background: #cbd5e1;
    }

        .status-live.進行中 {
            background: #dcfce7;
            color: #16a34a;
        }

        .status-live.已結束 {
            background: #fee2e2;
            color: #dc2626;
        }

        .status-live.中場暫停 {
            background: #fef3c7;
            color: #d97706;
        }

    .btn-save-record {
        background: #f59e0b;
        color: #fff;
        border: none;
        padding: 5px 12px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

    .saved-badge {
        background: #dcfce7;
        color: #16a34a;
        padding: 4px 10px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
    }

    .search-input {
        padding: 7px 12px;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        width: 260px;
    }

    .history-filter-bar {
        display: flex;
        flex-wrap: wrap;
        gap: 12px;
        align-items: flex-end;
        margin-top: 12px;
        padding: 12px 14px;
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        border-radius: 10px;
    }

    .history-filter-item {
        display: flex;
        flex-direction: column;
        gap: 4px;
        min-width: 150px;
    }

        .history-filter-item label {
            font-size: 12px;
            font-weight: 700;
            color: #475569;
        }

    .filter-select {
        padding: 6px 10px;
        border: 1px solid #cbd5e1;
        border-radius: 7px;
        background: #fff;
        font-size: 13px;
        color: #0f172a;
    }

    .history-filter-summary {
        margin-left: auto;
        display: flex;
        align-items: center;
        gap: 6px;
        flex-wrap: wrap;
    }

    .filter-chip {
        background: #e2e8f0;
        color: #334155;
        padding: 4px 9px;
        border-radius: 999px;
        font-size: 12px;
        font-weight: 700;
    }

        .filter-chip.prelim {
            background: #dbeafe;
            color: #1d4ed8;
        }

        .filter-chip.playoff {
            background: #fef3c7;
            color: #b45309;
        }

    .btn-reset-filter {
        background: #fff;
        color: #0f172a;
        border: 1px solid #cbd5e1;
        padding: 5px 10px;
        border-radius: 7px;
        font-size: 12px;
        font-weight: 700;
        cursor: pointer;
    }

    .stage-col {
        white-space: nowrap;
    }

    .cat-label {
        font-weight: 700;
        color: #0f172a;
        margin-bottom: 3px;
    }

    .stage-badge {
        display: inline-block;
        padding: 2px 8px;
        border-radius: 999px;
        font-size: 11px;
        font-weight: 800;
    }

        .stage-badge.prelim {
            background: #dbeafe;
            color: #1d4ed8;
            border: 1px solid #93c5fd;
        }

        .stage-badge.playoff {
            background: #fef3c7;
            color: #b45309;
            border: 1px solid #fcd34d;
        }

    .round-sub {
        font-size: 11px;
        color: #64748b;
        margin-top: 2px;
    }

    .btn-clear-all, .btn-delete-match, .btn-delete-row {
        background: #fee2e2;
        color: #ef4444;
        border: none;
        padding: 5px 10px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

    .empty-history {
        text-align: center;
        color: #94a3b8;
        padding: 24px;
        border: 1px dashed #cbd5e1;
        border-radius: 8px;
        margin-top: 12px;
    }

    .table-responsive {
        overflow-x: auto;
        margin-top: 12px;
    }

    .history-table {
        width: 100%;
        border-collapse: collapse;
        font-size: 13px;
    }

        .history-table th, .history-table td {
            padding: 10px;
            border-bottom: 1px solid #e2e8f0;
            text-align: left;
        }

    .time-col, .duration-col {
        font-family: monospace;
        white-space: nowrap;
    }

    .court-sub, .point-score {
        font-size: 11px;
        color: #64748b;
    }

    .teams-col {
        font-weight: bold;
    }

    .winner-text {
        color: #d97706;
        text-decoration: underline;
    }

    .winner-badge {
        background: #fef3c7;
        color: #b45309;
        padding: 3px 8px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        white-space: nowrap;
    }

    button:disabled {
        opacity: 0.55;
        cursor: not-allowed;
    }

    .dispatch-toast {
        position: fixed;
        right: 24px;
        bottom: 24px;
        z-index: 9999;
        background: #0f172a;
        color: #f8fafc;
        border: 1px solid #334155;
        border-left: 4px solid #22c55e;
        padding: 12px 16px;
        border-radius: 10px;
        font-size: 14px;
        font-weight: 600;
        box-shadow: 0 10px 25px rgba(15, 23, 42, 0.28);
        pointer-events: none;
    }

    .toast-fade-enter-active,
    .toast-fade-leave-active {
        transition: opacity 0.2s ease, transform 0.2s ease;
    }

    .toast-fade-enter-from,
    .toast-fade-leave-to {
        opacity: 0;
        transform: translateY(8px);
    }

    @media (max-width: 960px) {
        .qr-cards-grid, .reg-grid-db, .manager-layout {
            grid-template-columns: 1fr;
        }

        .history-filter-summary {
            margin-left: 0;
        }
    }
</style>