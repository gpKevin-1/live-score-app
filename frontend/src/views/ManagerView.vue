<script setup>
import { ref, computed, onMounted, watch, nextTick } from 'vue'
import { useRouter } from 'vue-router'
import * as signalR from '@microsoft/signalr'
import ScheduleTimetableModal from '../components/ScheduleTimetableModal.vue'

const router = useRouter()
const hubUrl = import.meta.env.VITE_HUB_URL || 'http://localhost:5190/scoreHub'
const apiBaseUrl = hubUrl.replace(/\/scoreHub\/?$/i, '')

const STORAGE_CLEARED_KEY = 'manager_groups_cleared_v1'
const STORAGE_COURT_COUNT_KEY = 'manager_court_count_v1'
const STORAGE_DRAW_KEY = 'tournament_draw_groups_v1'
const STORAGE_TIMETABLE_KEY = 'tournament_saved_timetables_v1'

// 各大區塊收折狀態（觀眾看板與裁判計分入口預設收折，要用再展開）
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

const getDefaultWaitingMatches = () => []

const savedCount = Number(localStorage.getItem(STORAGE_COURT_COUNT_KEY))
const courtCount = ref(savedCount >= 1 && savedCount <= 8 ? savedCount : 3)
const isClearedBefore = ref(localStorage.getItem(STORAGE_CLEARED_KEY) === 'true')

const courts = ref(getDefaultCourts(courtCount.value))

const customBaseOrigin = ref(
          typeof window !== 'undefined' ? window.location.origin : 'http://localhost:5173'
)
const boardQrCanvas = ref(null)
const adminQrCanvas = ref(null)
const copiedTarget = ref('')
const isTimetableOpen = ref(false)
const timetableSyncNonce = ref(0)

const boardUrl = computed(() => {
          const cleanOrigin = (customBaseOrigin.value || '').trim().replace(/\/+$/, '')
          return `${cleanOrigin}/board?courts=${courtCount.value}`
})

const adminUrl = computed(() => {
          const cleanOrigin = (customBaseOrigin.value || '').trim().replace(/\/+$/, '')
          return `${cleanOrigin}/admin?courts=${courtCount.value}`
})

const buildQrMatrix = (text) => {
          const bytes = new TextEncoder().encode(text)
          const bitLen = bytes.length * 8

          const capacities = [
            { version: 1, size: 21, dataBytes: 19 },
            { version: 2, size: 25, dataBytes: 34 },
            { version: 3, size: 29, dataBytes: 55 },
            { version: 4, size: 33, dataBytes: 80 },
            { version: 5, size: 37, dataBytes: 108 },
            { version: 6, size: 41, dataBytes: 136 },
            { version: 7, size: 45, dataBytes: 156 },
            { version: 8, size: 49, dataBytes: 194 },
            { version: 9, size: 53, dataBytes: 232 },
            { version: 10, size: 57, dataBytes: 274 }
          ]

          const spec =
            capacities.find((c) => bytes.length + 3 <= c.dataBytes) ||
            capacities[capacities.length - 1]
          const size = spec.size
          const matrix = Array.from({ length: size }, () => Array(size).fill(null))
          const reserved = Array.from({ length: size }, () => Array(size).fill(false))

          const placeFinder = (row, col) => {
            for (let r = -1; r <= 7; r++) {
              for (let c = -1; c <= 7; c++) {
                const rr = row + r
                const cc = col + c
                if (rr < 0 || rr >= size || cc < 0 || cc >= size) continue
                const isBorder = r === -1 || r === 7 || c === -1 || c === 7
                const isOuter = r === 0 || r === 6 || c === 0 || c === 6
                const isCenter = r >= 2 && r <= 4 && c >= 2 && c <= 4
                matrix[rr][cc] = !isBorder && (isOuter || isCenter)
                reserved[rr][cc] = true
              }
            }
          }

          placeFinder(0, 0)
          placeFinder(0, size - 7)
          placeFinder(size - 7, 0)

          for (let i = 8; i < size - 8; i++) {
            const val = i % 2 === 0
            if (!reserved[6][i]) {
              matrix[6][i] = val
              reserved[6][i] = true
            }
            if (!reserved[i][6]) {
              matrix[i][6] = val
              reserved[i][6] = true
            }
          }

          if (size - 8 >= 0) {
            matrix[size - 8][8] = true
            reserved[size - 8][8] = true
          }

          for (let i = 0; i < 9; i++) {
            if (i < size) {
              reserved[8][i] = true
              reserved[i][8] = true
            }
            if (size - 1 - i >= 0) {
              reserved[8][size - 1 - i] = true
              reserved[size - 1 - i][8] = true
            }
          }

          const bits = [0, 1, 0, 0]
          const lenVal = Math.min(bytes.length, 255)
          for (let b = 7; b >= 0; b--) bits.push((lenVal >> b) & 1)
          for (let i = 0; i < bytes.length; i++) {
            for (let b = 7; b >= 0; b--) bits.push((bytes[i] >> b) & 1)
          }
          const maxBits = spec.dataBytes * 8
          while (bits.length < maxBits && bits.length < bitLen + 4 + 8 + 4) bits.push(0)
          while (bits.length % 8 !== 0 && bits.length < maxBits) bits.push(0)
          let padToggle = true
          while (bits.length < maxBits) {
            const padByte = padToggle ? 0xec : 0x11
            for (let b = 7; b >= 0 && bits.length < maxBits; b--) {
              bits.push((padByte >> b) & 1)
            }
            padToggle = !padToggle
          }

          let bitIdx = 0
          let dirUp = true
          for (let col = size - 1; col > 0; col -= 2) {
            if (col === 6) col = 5
            for (let step = 0; step < size; step++) {
              const row = dirUp ? size - 1 - step : step
              for (let cOffset = 0; cOffset < 2; cOffset++) {
                const c = col - cOffset
                if (!reserved[row][c]) {
                  const bit = bitIdx < bits.length ? bits[bitIdx++] === 1 : (row + c) % 2 === 0
                  const masked = (row + c) % 2 === 0 ? !bit : bit
                  matrix[row][c] = masked
                }
              }
            }
            dirUp = !dirUp
          }

          return matrix
}

const renderQrToCanvas = (canvasEl, text) => {
          if (!canvasEl) return
          const ctx = canvasEl.getContext('2d')
          if (!ctx) return
          const matrix = buildQrMatrix(text)
          const count = matrix.length
          const scale = 6
          const quietZone = 4
          const totalPx = (count + quietZone * 2) * scale

          canvasEl.width = totalPx
          canvasEl.height = totalPx

          ctx.fillStyle = '#ffffff'
          ctx.fillRect(0, 0, totalPx, totalPx)

          ctx.fillStyle = '#0f172a'
          for (let r = 0; r < count; r++) {
            for (let c = 0; c < count; c++) {
              if (matrix[r][c]) {
                ctx.fillRect(
                  (c + quietZone) * scale,
                  (r + quietZone) * scale,
                  scale,
                  scale
                )
              }
            }
          }
}

const refreshQrCodes = async () => {
          if (!isQrSectionExpanded.value) return
          await nextTick()
          renderQrToCanvas(boardQrCanvas.value, boardUrl.value)
          renderQrToCanvas(adminQrCanvas.value, adminUrl.value)
}

watch([boardUrl, adminUrl, isQrSectionExpanded], () => {
          refreshQrCodes()
}, { immediate: true })

const copyLink = async (targetKey, urlText) => {
          try {
            await navigator.clipboard.writeText(urlText)
            copiedTarget.value = targetKey
            setTimeout(() => {
              if (copiedTarget.value === targetKey) copiedTarget.value = ''
            }, 2000)
          } catch {
            prompt('請手動複製以下連結：', urlText)
          }
}

const availableAdmins = ref([
          '裁判 A (王小明)',
          '裁判 B (李大華)',
          '裁判 C (張志豪)',
          '裁判 D (陳美玲)'
])
const newAdminName = ref('')

const registeredEntries = ref([])
const isLoadingEntries = ref(false)
const entriesLoadError = ref('')

const drawConfigsByCategory = ref({})

const DEFAULT_EVENT_TABS = ['男子雙打', '女子雙打', '女子單打', '男子單打', '混合雙打']
const selectedEventTab = ref('男子雙打')

const stageTab = ref('prelim')

const selectedPoolFilter = ref('ALL')
const entrySearchKeyword = ref('')
const targetCourtIdForDispatch = ref('court_1')
const targetRoundForDispatch = ref('預賽 / 小組賽')

const selectedPlayoffTeams = ref([])
const playoffMatchesByCategory = ref({})
const isGeneratingPlayoff = ref(false)

const draftQueueTeamA = ref(null)
const draftQueueTeamB = ref(null)

const restorePlayoffMatchesFromConfigs = (cfgMap) => {
          const restoredPlayoffs = { ...playoffMatchesByCategory.value }
          for (const [cat, cfg] of Object.entries(cfgMap || {})) {
            if (Array.isArray(cfg?.playoffMatches) && cfg.playoffMatches.length > 0) {
              restoredPlayoffs[cat] = cfg.playoffMatches.map((m, idx) => ({
                playoffMatchId: m.drawMatchId || `${cat}_ko_db_${idx}`,
                eventCategory: m.eventCategory || cat,
                poolId: m.poolId || 'playoff',
                poolName: m.poolName || '複賽',
                stageType: 'playoff',
                stageCode: 'PLAYOFF',
                playoffRoundNumber: Number(m.playoffRoundNumber || m.roundCode || 1) || 1,
                roundCode: Number(m.roundCode || m.playoffRoundNumber || 1) || 1,
                bracketCode: m.bracketCode || m.poolId || 'PLAYOFF',
                round: m.round || '複賽',
                teamA: m.teamA,
                teamB: m.teamB,
                teamAEntryId: m.teamAEntryId ?? null,
                teamBEntryId: m.teamBEntryId ?? null
              }))
            }
          }
          playoffMatchesByCategory.value = restoredPlayoffs
}

const loadDrawConfigsFromLocal = () => {
          try {
            const raw = localStorage.getItem(STORAGE_DRAW_KEY)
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
                localStorage.setItem(STORAGE_DRAW_KEY, JSON.stringify(drawConfigsByCategory.value))
                if (hasCategoryDraw(selectedEventTab.value) && stageTab.value === 'entries') {
                  stageTab.value = 'prelim'
                }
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

// 後端/抽籤設定決定的複賽規則（各組晉級數、抽籤或依名次排列、種子支線）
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
          const branchCount = Math.max(1, Number(pCfg.branchCount) || pools.length || 1)
          const seedCount = Math.max(0, Number(pCfg.seedCount) || 0)
          const seedBranchAssignments = Array.isArray(pCfg.seedBranchAssignments)
            ? pCfg.seedBranchAssignments
            : []

          return {
            poolAdvanceMap,
            totalConfiguredQuota,
            placementMode,
            placementModeLabel: placementMode === 'by_rank' ? '依名次/支線排定' : '隨機抽籤配對',
            branchCount,
            seedCount,
            seedBranchAssignments
          }
})

const getCategoryEntryCount = (tab) => {
          return registeredEntries.value.filter((e) => e.eventCategory === tab).length
}

const hasCategoryDraw = (tab) => {
          const cfg = drawConfigsByCategory.value[tab]
          return Boolean(cfg && Array.isArray(cfg.matches) && cfg.matches.length > 0)
}

const handleSelectEventTab = (tab) => {
          selectedEventTab.value = tab
          selectedPoolFilter.value = 'ALL'
          selectedPlayoffTeams.value = []
          stageTab.value = hasCategoryDraw(tab) ? 'prelim' : 'entries'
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

const filteredRegisteredEntries = computed(() => {
          return registeredEntries.value.filter((entry) => {
            if (entry.eventCategory !== selectedEventTab.value) return false

            const kw = entrySearchKeyword.value.trim().toLowerCase()
            if (!kw) return true

            return (
              (entry.displayTeamName || '').toLowerCase().includes(kw) ||
              (entry.playerName || '').toLowerCase().includes(kw) ||
              (entry.matchedPartnerName || '').toLowerCase().includes(kw) ||
              (entry.pairingCode || '').toLowerCase().includes(kw) ||
              (entry.skillLevel || '').toLowerCase().includes(kw)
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
              if (nextTab) {
                selectedEventTab.value = nextTab
              }
            }
            stageTab.value = hasCategoryDraw(selectedEventTab.value) ? 'prelim' : 'entries'
          } catch (e) {
            console.error('從後端撈取已報名組別失敗', e)
            entriesLoadError.value = '無法載入報名資料，請確認後端 API 是否已啟動。'
          } finally {
            isLoadingEntries.value = false
          }
}

const waitingMatches = ref(getDefaultWaitingMatches())
const dbMaxMatchNumber = ref(0)
const nextAutoMatchId = ref('match_01')

const matchHistory = ref([])
const searchQuery = ref('')

const normalizeTeamToken = (name) => String(name || '').trim().toLowerCase()

const resolveMatchStageCode = (item, fallbackStageCode = '') => {
          const rawStage = String(item?.stageCode || item?.stageType || '')
            .trim()
            .toUpperCase()
          if (rawStage === 'PLAYOFF') return 'PLAYOFF'
          if (rawStage === 'PRELIM' || rawStage === 'GROUP') return 'PRELIM'

          const stageText = `${item?.round || ''} ${item?.poolName || ''}`
          if (/複賽|決賽|準決賽|會師|晉級/.test(stageText)) return 'PLAYOFF'
          if (/預賽|循環|小組/.test(stageText)) return 'PRELIM'

          const cleanFallback = String(fallbackStageCode || '').trim().toUpperCase()
          if (cleanFallback === 'PLAYOFF' || cleanFallback === 'PRELIM') return cleanFallback
          return 'PRELIM'
}

const buildStagePairToken = (category, stageCode, teamA, teamB) => {
          const a = normalizeTeamToken(teamA)
          const b = normalizeTeamToken(teamB)
          if (!a || !b) return ''

          const cat = normalizeTeamToken(category) || '*'
          const stage = stageCode || 'PRELIM'
          const sortedPair = [a, b].sort().join('__vs__')
          return `${cat}::${stage}::${sortedPair}`
}

const isMatchAlreadyFinished = (drawnMatch, fallbackStageCode = '') => {
          const cat = drawnMatch?.eventCategory || selectedEventTab.value || ''
          const stageCode = resolveMatchStageCode(drawnMatch, fallbackStageCode)
          const targetKey = buildStagePairToken(cat, stageCode, drawnMatch?.teamA, drawnMatch?.teamB)
          if (!targetKey) return false

          return (matchHistory.value || []).some((rec) => {
            const recCat = rec?.eventCategory || cat
            const recStage = resolveMatchStageCode(rec)
            const recKey = buildStagePairToken(recCat, recStage, rec?.teamA, rec?.teamB)
            return recKey === targetKey
          })
}

const isDrawnMatchFinished = (drawnMatch, fallbackStageCode = '') => {
          return isMatchAlreadyFinished(drawnMatch, fallbackStageCode)
}

const poolStandingsByCategory = computed(() => {
          const cfg = currentCategoryDraw.value
          const cat = selectedEventTab.value
          const pools = Array.isArray(cfg?.pools) ? cfg.pools : []
          const advanceMap = activePlayoffRule.value.poolAdvanceMap || {}

          const teamToPool = new Map()
          for (const p of pools) {
            for (const t of p.teams || []) {
              const name = (t.displayTeamName || t.name || '').trim()
              if (name) {
                teamToPool.set(name, { poolId: p.poolId, poolName: p.poolName })
              }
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
            if (
              winner === aName ||
              (winner === '平手' && (setA > setB || (setA === setB && scoreA > scoreB)))
            ) {
              statA.wins += 1
              statB.losses += 1
            } else if (
              winner === bName ||
              (winner === '平手' && (setB > setA || (setA === setB && scoreB > scoreA)))
            ) {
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

// 依後端抽籤設定決定「抽」或「排」來排列已勾選的晉級隊伍
const arrangeSelectedTeamsBySettings = (checkedTeamNames, standingsGroups, rule) => {
          const uniqueChecked = Array.from(
            new Set((checkedTeamNames || []).map((n) => String(n || '').trim()).filter(Boolean))
          )

          const rankLookup = new Map()
          standingsGroups.forEach((grp, gIdx) => {
            ;(grp.rows || []).forEach((row) => {
              rankLookup.set(row.teamName, {
                poolIndex: gIdx,
                rank: row.rank || 999
              })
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

// 同步更新已儲存的時間表快照（Neon + 本機快取），讓複賽對決人名與時段跟著更新
const syncUpdatedTimetableAfterPlayoffChange = async (categoryName, updatedDrawMap) => {
          const parseClock = (hhmm) => {
            const [h, m] = String(hhmm || '09:00').split(':').map(Number)
            return (Number.isNaN(h) ? 9 : h) * 60 + (Number.isNaN(m) ? 0 : m)
          }
          const formatClock = (mins) => {
            const norm = (((mins % (24 * 60)) + 24 * 60) % (24 * 60))
            return `${String(Math.floor(norm / 60)).padStart(2, '0')}:${String(norm % 60).padStart(2, '0')}`
          }

          const buildRowsFromDrawMap = (catFilter, cCount, startClock, durMin, bufMin, restGap) => {
            const cols = Math.max(1, Math.min(8, Number(cCount) || 4))
            const cats =
              catFilter === 'ALL'
                ? Object.keys(updatedDrawMap || {}).filter((k) => {
                    const c = updatedDrawMap[k]
                    return (
                      (Array.isArray(c?.matches) && c.matches.length > 0) ||
                      (Array.isArray(c?.playoffMatches) && c.playoffMatches.length > 0)
                    )
                  })
                : [catFilter].filter((k) => {
                    const c = updatedDrawMap?.[k]
                    return (
                      (Array.isArray(c?.matches) && c.matches.length > 0) ||
                      (Array.isArray(c?.playoffMatches) && c.playoffMatches.length > 0)
                    )
                  })

            const queues = cats.map((cat) => {
              const cfg = updatedDrawMap[cat] || {}
              const prelim = (Array.isArray(cfg.matches) ? cfg.matches : []).map((m, idx) => ({
                ...m,
                eventCategory: m.eventCategory || cat,
                stageCode: 'PRELIM',
                roundCode: 0,
                orderIndex: idx + 1
              }))
              const playoff = (Array.isArray(cfg.playoffMatches) ? cfg.playoffMatches : []).map(
                (m, idx) => ({
                  ...m,
                  eventCategory: m.eventCategory || cat,
                  poolName: m.poolName || m.round || '複賽',
                  stageCode: 'PLAYOFF',
                  roundCode: Number(m.roundCode || m.playoffRoundNumber || 1) || 1,
                  orderIndex: prelim.length + idx + 1
                })
              )
              return [...prelim, ...playoff]
            })

            const pending = []
            let keepLoop = true
            while (keepLoop) {
              keepLoop = false
              for (const q of queues) {
                if (q.length > 0) {
                  keepLoop = true
                  pending.push(q.shift())
                }
              }
            }

            const baseMins = parseClock(startClock)
            const duration = Math.max(5, Number(durMin) || 25)
            const step = duration + Math.max(0, Number(bufMin) || 0)
            const rest = Math.max(0, Number(restGap) || 0)

            const lastPlayedByTeam = new Map()
            const lastPrelimSlotByCat = new Map()
            const lastPlayoffRoundByCat = new Map()
            const rows = []
            let slotIdx = 0
            const maxSlots = Math.max(pending.length * 4 + 20, 120)

            while (pending.length > 0 && slotIdx < maxSlots) {
              const busyTeams = new Set()
              const prelimCatsInSlot = new Set()
              const playoffCatsInSlot = new Set()
              const cells = Array.from({ length: cols }, () => null)

              const canPlace = (item) => {
                if (item.stageCode !== 'PLAYOFF') return true
                const cat = item.eventCategory
                const rCode = item.roundCode || 1
                if (pending.some((p) => p.eventCategory === cat && p.stageCode === 'PRELIM')) return false
                if (prelimCatsInSlot.has(cat) || playoffCatsInSlot.has(cat)) return false
                const lastPrelim = lastPrelimSlotByCat.get(cat)
                if (lastPrelim !== undefined && slotIdx <= lastPrelim) return false
                if (
                  pending.some(
                    (p) =>
                      p.eventCategory === cat &&
                      p.stageCode === 'PLAYOFF' &&
                      (p.roundCode || 1) < rCode
                  )
                ) {
                  return false
                }
                for (const [k, prevSlot] of lastPlayoffRoundByCat.entries()) {
                  if (k.startsWith(`${cat}::r_`)) {
                    const prevR = Number(k.split('::r_')[1]) || 0
                    if (prevR < rCode && slotIdx <= prevSlot) return false
                  }
                }
                return true
              }

              for (let c = 0; c < cols; c++) {
                let idx = pending.findIndex((it) => {
                  if (!canPlace(it)) return false
                  const tKeys = [it.teamA, it.teamB]
                    .map((n) => String(n || '').trim().toLowerCase())
                    .filter(Boolean)
                  if (tKeys.some((t) => busyTeams.has(t))) return false
                  return !tKeys.some((t) => {
                    const prev = lastPlayedByTeam.get(t)
                    return prev !== undefined && slotIdx - prev <= rest
                  })
                })

                if (idx === -1) {
                  idx = pending.findIndex((it) => {
                    if (!canPlace(it)) return false
                    const tKeys = [it.teamA, it.teamB]
                      .map((n) => String(n || '').trim().toLowerCase())
                      .filter(Boolean)
                    return !tKeys.some((t) => busyTeams.has(t))
                  })
                }

                if (idx !== -1) {
                  const [picked] = pending.splice(idx, 1)
                  const tKeys = [picked.teamA, picked.teamB]
                    .map((n) => String(n || '').trim().toLowerCase())
                    .filter(Boolean)
                  tKeys.forEach((t) => {
                    busyTeams.add(t)
                    lastPlayedByTeam.set(t, slotIdx)
                  })
                  if (picked.stageCode === 'PRELIM') {
                    prelimCatsInSlot.add(picked.eventCategory)
                    lastPrelimSlotByCat.set(picked.eventCategory, slotIdx)
                  } else {
                    playoffCatsInSlot.add(picked.eventCategory)
                    lastPlayoffRoundByCat.set(`${picked.eventCategory}::r_${picked.roundCode || 1}`, slotIdx)
                  }
                  cells[c] = picked
                }
              }

              const startM = baseMins + slotIdx * step
              const endM = startM + duration
              rows.push({
                slotIndex: slotIdx + 1,
                timeRange: `${formatClock(startM)} - ${formatClock(endM)}`,
                hasPlayoffInRow: cells.some((x) => x && x.stageCode === 'PLAYOFF'),
                cells
              })
              slotIdx++
            }

            return rows
          }

          let localCache = {}
          try {
            localCache = JSON.parse(localStorage.getItem(STORAGE_TIMETABLE_KEY) || '{}') || {}
          } catch {
            localCache = {}
          }

          const keysToRefresh = Array.from(
            new Set(['ALL', `cat_${categoryName}`, ...Object.keys(localCache || {})])
          )

          const nowLabel = new Date().toLocaleString('zh-TW', { hour12: false })

          for (const key of keysToRefresh) {
            let baseMeta = localCache[key] || null
            if (!baseMeta) {
              try {
                const getRes = await fetch(
                  `${apiBaseUrl}/api/matches/timetables?timetableKey=${encodeURIComponent(key)}`
                )
                if (getRes.ok) {
                  baseMeta = await getRes.json()
                }
              } catch {
                // 忽略無紀錄的 key
              }
            }
            if (!baseMeta) continue

            const catFilter =
              baseMeta.categoryFilter || (key === 'ALL' ? 'ALL' : key.replace(/^cat_/, ''))
            const cCount = Number(baseMeta.courtCount) || courtCount.value || 4
            const sClock = baseMeta.startTime || '09:00'
            const dMin = Number(baseMeta.matchDurationMin) || 25
            const bMin = Number(baseMeta.bufferMin) || 5
            const rGap = Number(baseMeta.restSlotsRequired) || 1

            const nextRows = buildRowsFromDrawMap(catFilter, cCount, sClock, dMin, bMin, rGap)
            const totalCount = nextRows.reduce((acc, r) => acc + r.cells.filter(Boolean).length, 0)
            const playoffCount = nextRows.reduce(
              (acc, r) => acc + r.cells.filter((c) => c && c.stageCode === 'PLAYOFF').length,
              0
            )

            const updatedPayload = {
              ...baseMeta,
              timetableKey: key,
              categoryFilter: catFilter,
              courtCount: cCount,
              startTime: sClock,
              matchDurationMin: dMin,
              bufferMin: bMin,
              restSlotsRequired: rGap,
              rows: nextRows,
              summary: {
                ...(baseMeta.summary || {}),
                totalScheduledCount: totalCount,
                playoffScheduledCount: playoffCount,
                totalSlots: nextRows.length
              },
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
              console.warn(`同步更新時間表 (${key}) 至 Neon 失敗:`, err)
            }
          }

          try {
            localStorage.setItem(STORAGE_TIMETABLE_KEY, JSON.stringify(localCache))
          } catch (err) {
            console.warn('更新本機時間表快取失敗:', err)
          }

          timetableSyncNonce.value += 1
}

// 依勾選隊伍與後端設定（抽籤或依名次排定）產生複賽對戰，存入 Neon 並更新時間表
const generatePlayoffDraw = async () => {
          if (isGeneratingPlayoff.value) return
          const category = selectedEventTab.value
          const rule = activePlayoffRule.value
          const orderedTeams = arrangeSelectedTeamsBySettings(
            selectedPlayoffTeams.value,
            poolStandingsByCategory.value,
            rule
          )

          if (orderedTeams.length < 2) {
            alert('請先勾選至少 2 支晉級隊伍再產生複賽對戰！')
            return
          }

          isGeneratingPlayoff.value = true
          try {
            const pairs = []
            for (let i = 0; i + 1 < orderedTeams.length; i += 2) {
              pairs.push({
                playoffMatchId: `${category}_ko_${Date.now()}_${i}`,
                eventCategory: category,
                poolId: 'playoff',
                poolName: '複賽',
                stageType: 'playoff',
                stageCode: 'PLAYOFF',
                playoffRoundNumber: 1,
                roundCode: 1,
                bracketCode: 'PLAYOFF_R1',
                round: '複賽',
                teamA: orderedTeams[i],
                teamB: orderedTeams[i + 1]
              })
            }

            const nextPlayoffMap = {
              ...playoffMatchesByCategory.value,
              [category]: pairs
            }
            playoffMatchesByCategory.value = nextPlayoffMap

            const playoffPayloadMatches = pairs.map((pm, idx) => ({
              drawMatchId: pm.playoffMatchId,
              poolId: 'playoff',
              poolName: '複賽',
              eventCategory: category,
              stageType: 'playoff',
              stageCode: 'PLAYOFF',
              playoffRoundNumber: 1,
              roundCode: 1,
              bracketCode: 'PLAYOFF_R1',
              round: '複賽',
              teamA: pm.teamA,
              teamB: pm.teamB,
              sortOrder: idx + 1
            }))

            const existingCfg = drawConfigsByCategory.value[category] || {}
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
            localStorage.setItem(STORAGE_DRAW_KEY, JSON.stringify(updatedDrawMap))

            const res = await fetch(`${apiBaseUrl}/api/matches/draw-configs`, {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({
                eventCategory: category,
                roundLabel: '複賽',
                isPlayoff: true,
                matches: playoffPayloadMatches
              })
            })
            if (!res.ok) {
              const errText = await res.text()
              throw new Error(errText || `HTTP ${res.status}`)
            }

            await syncUpdatedTimetableAfterPlayoffChange(category, updatedDrawMap)
            alert(
              `✅ 已依後端設定（${rule.placementModeLabel}）產生「${category}」複賽對戰（${pairs.length} 場），並已存入 Neon 與更新時間表！`
            )
          } catch (e) {
            console.error('儲存複賽對戰至 Neon 失敗:', e)
            alert(`⚠️ 複賽對戰已在畫面產生，但寫入資料庫失敗：${e.message || '請檢查後端連線'}`)
          } finally {
            isGeneratingPlayoff.value = false
          }
}

const formatMatchIdByNumber = (num) => {
          return num < 10 ? `match_0${num}` : `match_${num}`
}

const extractMatchNumber = (matchId) => {
          if (!matchId) return 0
          const m = String(matchId).match(/(\d+)$/)
          return m ? Number(m[1]) : 0
}

const computeNextMatchId = () => {
          let maxNum = dbMaxMatchNumber.value

          for (const w of waitingMatches.value) {
            maxNum = Math.max(maxNum, extractMatchNumber(w.id))
          }
          for (const c of courts.value) {
            maxNum = Math.max(maxNum, extractMatchNumber(c.matchId))
          }
          for (const h of matchHistory.value) {
            maxNum = Math.max(maxNum, extractMatchNumber(h.matchId))
          }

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

const dispatchDrawnMatchToCourt = async (drawnMatch, explicitCourtId = null, fallbackStageCode = '') => {
          if (isMatchAlreadyFinished(drawnMatch, fallbackStageCode)) {
            alert(
              `⚠️ 此對戰（${drawnMatch.teamA} VS ${drawnMatch.teamB}）已存在於「已完賽歷史紀錄」，無法重複安排上場！`
            )
            return
          }

          const chosenCourtId = explicitCourtId || targetCourtIdForDispatch.value
          const court = courts.value.find((c) => c.courtId === chosenCourtId) || courts.value[0]
          if (!court) return

          if (court.status === '已結束' && !court.isSaved) {
            const proceed = confirm(
              `⚠️ ${court.name} 的上一場比賽尚未儲存紀錄！確定要直接帶入新對戰覆蓋嗎？`
            )
            if (!proceed) return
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
          court.isSaved = false
          court.isReadyForReferee = false

          localStorage.removeItem(STORAGE_CLEARED_KEY)
          isClearedBefore.value = false

          await broadcastCourtUpdate(court)
          nextAutoMatchId.value = computeNextMatchId()
}

const addDrawnMatchToWaitingQueue = (drawnMatch, fallbackStageCode = '') => {
          if (isMatchAlreadyFinished(drawnMatch, fallbackStageCode)) {
            alert(
              `⚠️ 此對戰（${drawnMatch.teamA} VS ${drawnMatch.teamB}）已存在於「已完賽歷史紀錄」，無法再加入等待區！`
            )
            return
          }

          const stageCode = resolveMatchStageCode(drawnMatch, fallbackStageCode)
          const newId = computeNextMatchId()
          waitingMatches.value.push({
            id: newId,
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

          localStorage.removeItem(STORAGE_CLEARED_KEY)
          isClearedBefore.value = false
          nextAutoMatchId.value = computeNextMatchId()
}

const handleTimetableDispatchToCourt = async (drawnMatch, courtId) => {
          await dispatchDrawnMatchToCourt(drawnMatch, courtId)
          isTimetableOpen.value = false
}

const dispatchEntryToCourt = async (entry, side, roundOverride = null) => {
          const court =
            courts.value.find((c) => c.courtId === targetCourtIdForDispatch.value) || courts.value[0]
          if (!court) return

          if (court.status === '已結束' && !court.isSaved) {
            const proceed = confirm(
              `⚠️ ${court.name} 的上一場比賽尚未儲存紀錄！確定要直接帶入新選手覆蓋嗎？`
            )
            if (!proceed) return
          }

          const isFreshMatch = court.status === '已結束' || (!court.teamA && !court.teamB)
          if (isFreshMatch) {
            court.matchId = computeNextMatchId()
            court.scoreA = 0
            court.scoreB = 0
            court.setA = 0
            court.setB = 0
            court.currentSet = 1
            court.server = 'A'
            court.status = '準備中'
            court.elapsedSeconds = 0
            court.isSaved = false
          }

          court.eventCategory = entry.eventCategory || selectedEventTab.value || court.eventCategory
          court.round =
            roundOverride ||
            (stageTab.value === 'knockout'
              ? '複賽'
              : targetRoundForDispatch.value || court.round || '預賽 / 小組賽')
          court.isReadyForReferee = false

          if (side === 'A') {
            court.teamA = entry.displayTeamName
            court.teamAEntryId = entry.entryId ?? null
          } else {
            court.teamB = entry.displayTeamName
            court.teamBEntryId = entry.entryId ?? null
          }

          localStorage.removeItem(STORAGE_CLEARED_KEY)
          isClearedBefore.value = false

          await broadcastCourtUpdate(court)
          nextAutoMatchId.value = computeNextMatchId()
}

const selectEntryForWaitingQueue = (entry, side) => {
          if (side === 'A') {
            draftQueueTeamA.value = entry
          } else {
            draftQueueTeamB.value = entry
          }
}

const addDraftPairToWaitingMatches = () => {
          if (!draftQueueTeamA.value || !draftQueueTeamB.value) {
            alert('請先分別點選「+池A」與「+池B」！')
            return
          }

          const newId = computeNextMatchId()
          const eventCat =
            draftQueueTeamA.value.eventCategory ||
            draftQueueTeamB.value.eventCategory ||
            selectedEventTab.value

          waitingMatches.value.push({
            id: newId,
            eventCategory: eventCat,
            round:
              stageTab.value === 'knockout'
                ? '複賽'
                : targetRoundForDispatch.value || '預賽 / 小組賽',
            teamA: draftQueueTeamA.value.displayTeamName,
            teamB: draftQueueTeamB.value.displayTeamName,
            teamAEntryId: draftQueueTeamA.value.entryId ?? null,
            teamBEntryId: draftQueueTeamB.value.entryId ?? null
          })

          localStorage.removeItem(STORAGE_CLEARED_KEY)
          isClearedBefore.value = false

          draftQueueTeamA.value = null
          draftQueueTeamB.value = null
          nextAutoMatchId.value = computeNextMatchId()
}

const filteredHistory = computed(() => {
          if (!searchQuery.value.trim()) return matchHistory.value
          const kw = searchQuery.value.toLowerCase().trim()
          return matchHistory.value.filter(
            (record) =>
              record.matchId.toLowerCase().includes(kw) ||
              record.teamA.toLowerCase().includes(kw) ||
              record.teamB.toLowerCase().includes(kw) ||
              record.assignedAdmin.toLowerCase().includes(kw) ||
              record.courtName.toLowerCase().includes(kw) ||
              (record.eventCategory && record.eventCategory.toLowerCase().includes(kw))
          )
})

let connection = null

const formatTime = (totalSeconds) => {
          const mins = Math.floor(totalSeconds / 60)
          const secs = totalSeconds % 60
          return `${mins.toString().padStart(2, '0')}:${secs.toString().padStart(2, '0')}`
}

const loadHistoryFromDb = async () => {
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/history`)
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            const data = await res.json()
            matchHistory.value = Array.isArray(data) ? data : []
          } catch (e) {
            console.error('從 Neon 撈取歷史紀錄失敗', e)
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
            court.scoreA = state.teamAScore ?? 0
            court.scoreB = state.teamBScore ?? 0
            court.setA = state.setA ?? 0
            court.setB = state.setB ?? 0
            court.currentSet = state.currentSet ?? 1
            court.teamA = state.teamAName
            court.teamB = state.teamBName
            court.status = state.status || '準備中'
            court.elapsedSeconds = state.elapsedSeconds ?? 0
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
            console.log('大會管理端：SignalR 連線並同步場地成功！')
          } catch (err) {
            console.error('大會管理端連線失敗: ', err)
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
              const ok = confirm(
                '⚠️ 部分即將移除的場地目前「進行中」或「已結束尚未存檔」，確定要減少場地數量嗎？'
              )
              if (!ok) return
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
          localStorage.setItem(STORAGE_COURT_COUNT_KEY, String(targetCount))
          nextAutoMatchId.value = computeNextMatchId()
}

const clearAllGroups = async () => {
          const ok = confirm(
            '⚠️ 確定要清空「各場地運作與裁判指派總覽」的人員、裁判與目前場地資料（matches），並將各場地編號歸零（match_00）嗎？\n（已完賽歷史紀錄庫 match_log、抽籤設定與報名資料庫皆會完整保留）'
          )
          if (!ok) return

          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/clear-courts`, {
              method: 'DELETE'
            })
            if (!res.ok) {
              const errText = await res.text()
              throw new Error(errText || `HTTP ${res.status}`)
            }

            waitingMatches.value = []
            isClearedBefore.value = true
            localStorage.setItem(STORAGE_CLEARED_KEY, 'true')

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
              court.isSaved = false
              court.isReadyForReferee = false

              await broadcastCourtUpdate(court, { silentNoConnection: true })
            }

            nextAutoMatchId.value = 'match_01'
            alert('✅ 已清空各場地人員與狀態（matches），並將各場地編號歸零（match_00）！')
          } catch (e) {
            console.error('清空各場地資料失敗', e)
            alert(`❌ 清空各場地資料失敗：${e.message || '請檢查後端連線！'}`)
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
          const timeString = `${now.getFullYear()}/${(now.getMonth() + 1)
            .toString()
            .padStart(2, '0')}/${now.getDate().toString().padStart(2, '0')} ${now
            .getHours()
            .toString()
            .padStart(2, '0')}:${now.getMinutes().toString().padStart(2, '0')}`

          const record = {
            recordId: Date.now(),
            matchId: court.matchId,
            courtId: court.courtId,
            courtName: court.name,
            eventCategory: court.eventCategory || '',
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
            alert(`✅ 比賽紀錄已存入 Neon（match_log）！\n【${court.teamA} vs ${court.teamB}】\n勝方：${winner}`)
          } catch (e) {
            console.error('儲存歷史紀錄到 Neon 失敗', e)
            alert('❌ 儲存歷史紀錄到資料庫失敗，請檢查後端連線！')
          }
}

const deleteHistoryRecord = async (recordId) => {
          if (!confirm('確定要刪除這筆比賽紀錄嗎？')) return
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/history/${recordId}`, {
              method: 'DELETE'
            })
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            matchHistory.value = matchHistory.value.filter((r) => r.recordId !== recordId)
            await refreshNextMatchIdFromDb()
          } catch (e) {
            console.error('刪除歷史紀錄失敗', e)
            alert('❌ 刪除失敗，請稍後再試')
          }
}

const clearAllHistory = async () => {
          if (!confirm('⚠️ 警告：確定要清空「所有」歷史比賽紀錄嗎？')) return
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/history`, {
              method: 'DELETE'
            })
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
            const proceed = confirm(
              `⚠️ ${court.name} 的上一場比賽尚未儲存紀錄！確定要直接覆蓋嗎？`
            )
            if (!proceed) return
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
          court.isSaved = false
          court.isReadyForReferee = false

          waitingMatches.value = waitingMatches.value.filter((m) => m.id !== waitingMatch.id)

          await broadcastCourtUpdate(court)
          nextAutoMatchId.value = computeNextMatchId()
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
            court.isSaved = false
          }
          court.status = '準備中'
          court.isReadyForReferee = true

          await broadcastCourtUpdate(court)
          alert(
            `📣 已通知 ${court.name} 裁判端！\n選手：【${court.teamA} VS ${court.teamB}】\n裁判端現在可以點擊「▶ 開始比賽」。`
          )
}

const broadcastCourtUpdate = async (court, options = {}) => {
          if (connection && connection.state === signalR.HubConnectionState.Connected) {
            try {
              await connection.invoke('UpdateScore', {
                courtId: court.courtId,
                matchId: court.matchId,
                eventCategory: court.eventCategory || '男子單打',
                round: court.round || '預賽 / 小組賽',
                assignedAdmin: court.assignedAdmin || '尚未指派',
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
            alert('⚠️ SignalR 尚未連線到後端伺服器，無法同步資料！')
          }
}
</script>

<template>
    <div class="manager-container">
        <header class="header">
            <h1>📋 大會賽程點單與報名管理中心</h1>
            <p>切換組別與循環賽（預賽）／複賽階段，確認晉級隊伍產生複賽對戰並同步更新時間表</p>
        </header>

        <div class="top-toolbar">
            <div class="toolbar-item">
                <label for="court-count-select"><strong>🏟️ 場地數量設定：</strong></label>
                <select id="court-count-select"
                        :value="courtCount"
                        @change="updateCourtCount($event.target.value)"
                        class="toolbar-select">
                    <option v-for="n in 8" :key="n" :value="n">{{ n }} 個場地</option>
                </select>
                <span class="toolbar-hint">（目前顯示 {{ courts.length }} 個場地）</span>
            </div>

            <div class="toolbar-actions">
                <button @click="goToDrawSettings" class="btn-draw-settings" type="button">
                    ⚙️ 賽程分組與抽籤設定
                </button>
                <button @click="goToRegistrationHome" class="btn-registration-home" type="button">
                    📝 前往報名首頁 ↗
                </button>
                <button @click="clearAllGroups" class="btn-clear-groups" type="button">
                    🗑️ 清空各場地總覽
                </button>
            </div>
        </div>

        <!-- 1. 觀眾看板與裁判計分入口（預設收折） -->
        <section class="qr-share-section">
            <div class="qr-section-header section-toggle-header" @click="isQrSectionExpanded = !isQrSectionExpanded">
                <div class="section-title-group">
                    <h2>📱 觀眾看板與裁判計分入口（連結與 QR Code）</h2>
                    <span class="collapse-hint">
                        {{ isQrSectionExpanded ? '已展開（平時可收折以節省空間）' : '已收折（點擊展開查看連結與 QR Code）' }}
                    </span>
                </div>

                <div class="header-right-controls" @click.stop>
                    <div v-if="isQrSectionExpanded" class="origin-editor">
                        <label for="base-origin-input">入口網域 / 區網 IP：</label>
                        <input id="base-origin-input"
                               v-model="customBaseOrigin"
                               type="text"
                               class="input-field origin-input"
                               placeholder="例如：http://192.168.1.105:5173" />
                    </div>
                    <button type="button"
                            class="btn-collapse-toggle"
                            @click="isQrSectionExpanded = !isQrSectionExpanded">
                        {{ isQrSectionExpanded ? '▲ 收折' : '▼ 展開' }}
                    </button>
                </div>
            </div>

            <div v-if="isQrSectionExpanded" class="qr-cards-grid">
                <div class="qr-card">
                    <div class="qr-card-top">
                        <div>
                            <h3>📺 觀眾端看板（Board）</h3>
                            <p class="qr-desc">觀眾掃描或點開後可自行切換想看的場地</p>
                        </div>
                        <span class="qr-badge board-badge">/board</span>
                    </div>

                    <div class="qr-body">
                        <canvas ref="boardQrCanvas" class="qr-canvas"></canvas>
                        <div class="qr-link-box">
                            <input :value="boardUrl" readonly type="text" class="input-field qr-url-input" />
                            <div class="qr-btn-row">
                                <button @click="copyLink('board', boardUrl)" class="btn-primary" type="button">
                                    {{ copiedTarget === 'board' ? '✅ 已複製' : '📋 複製觀眾連結' }}
                                </button>
                                <a :href="boardUrl" target="_blank" rel="noopener noreferrer" class="btn-open-link">
                                    ↗ 開啟看板
                                </a>
                            </div>
                        </div>
                    </div>
                </div>

                <div class="qr-card">
                    <div class="qr-card-top">
                        <div>
                            <h3>🏸 裁判端計分（Admin 統一入口）</h3>
                            <p class="qr-desc">所有裁判統一由此進入（預設第一場地），再自行選場地</p>
                        </div>
                        <span class="qr-badge admin-badge">/admin</span>
                    </div>

                    <div class="qr-body">
                        <canvas ref="adminQrCanvas" class="qr-canvas"></canvas>
                        <div class="qr-link-box">
                            <input :value="adminUrl" readonly type="text" class="input-field qr-url-input" />
                            <div class="qr-btn-row">
                                <button @click="copyLink('admin', adminUrl)" class="btn-primary" type="button">
                                    {{ copiedTarget === 'admin' ? '✅ 已複製' : '📋 複製裁判連結' }}
                                </button>
                                <a :href="adminUrl" target="_blank" rel="noopener noreferrer" class="btn-open-link">
                                    ↗ 開啟裁判頁
                                </a>
                            </div>
                        </div>
                    </div>
                </div>
            </div>
        </section>

        <!-- 2. 賽程分組與組別名單帶入區 -->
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
                        <input v-model="newAdminName" placeholder="例如：裁判 E (王大明)" class="input-field" type="text" />
                        <button @click="addNewAdmin" class="btn-primary" type="button">新增裁判</button>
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
                            <h3>🎯 組別賽程與名單（目前檢視：{{ selectedEventTab }}）</h3>
                            <p class="db-reg-sub">先選競賽組別，再切換「循環賽（預賽）」或「複賽」帶入目標場地</p>
                        </div>
                        <div class="header-mini-actions">
                            <button @click="goToDrawSettings" class="btn-draw-mini" type="button">
                                🎲 前往抽籤設定
                            </button>
                            <button @click="isTimetableOpen = true" class="btn-timetable-mini" type="button">
                                📅 賽程時間表
                            </button>
                            <button @click="loadDrawConfigs(); loadRegisteredEntriesFromDb(); loadHistoryFromDb()"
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
                                🔄 循環賽（預賽）（{{ currentCategoryDraw ? currentCategoryDraw.matches.length : 0 }} 場）
                            </button>
                            <button type="button"
                                    class="mode-btn"
                                    :class="{ active: stageTab === 'knockout' }"
                                    @click="stageTab = 'knockout'">
                                🏅 複賽（確認晉級與對戰）
                            </button>
                            <button type="button"
                                    class="mode-btn"
                                    :class="{ active: stageTab === 'entries' }"
                                    @click="stageTab = 'entries'">
                                📋 已報名名單（{{ getCategoryEntryCount(selectedEventTab) }} 隊）
                            </button>
                        </div>
                    </div>

                    <div class="dispatch-control-bar">
                        <div class="dispatch-field">
                            <label>目標場地：</label>
                            <select v-model="targetCourtIdForDispatch" class="input-field compact-select">
                                <option v-for="(court, idx) in courts" :key="court.courtId" :value="court.courtId">
                                    C{{ idx + 1 }}（{{ court.name.split(' ')[0] }}{{ court.name.split(' ')[1] }}）
                                </option>
                            </select>
                        </div>

                        <div v-if="stageTab === 'entries'" class="dispatch-field">
                            <label>賽程階段：</label>
                            <select v-model="targetRoundForDispatch" class="input-field compact-select">
                                <option value="預賽 / 小組賽">預賽 / 小組賽</option>
                                <option value="複賽">複賽</option>
                                <option value="準決賽">準決賽</option>
                                <option value="決賽 / 銅牌戰">決賽 / 銅牌戰</option>
                            </select>
                        </div>

                        <div v-if="stageTab !== 'knockout'" class="dispatch-field search-field">
                            <input v-model="entrySearchKeyword"
                                   type="text"
                                   class="input-field compact-input"
                                   placeholder="🔍 搜尋隊伍 / 選手姓名..." />
                        </div>
                    </div>

                    <div v-if="draftQueueTeamA || draftQueueTeamB" class="draft-queue-bar">
                        <div class="draft-pair-info">
                            <span>📥 等待池暫存（{{ nextAutoMatchId }}）：</span>
                            <strong>A隊：{{ draftQueueTeamA ? draftQueueTeamA.displayTeamName : '未選' }}</strong>
                            <span class="vs">VS</span>
                            <strong>B隊：{{ draftQueueTeamB ? draftQueueTeamB.displayTeamName : '未選' }}</strong>
                        </div>
                        <div class="draft-pair-actions">
                            <button @click="addDraftPairToWaitingMatches" class="btn-success btn-sm" type="button">
                                加入左側等待池
                            </button>
                            <button @click="draftQueueTeamA = null; draftQueueTeamB = null"
                                    class="btn-clear-draft"
                                    type="button">
                                清除
                            </button>
                        </div>
                    </div>

                    <template v-if="stageTab === 'prelim'">
                        <div v-if="!currentCategoryDraw" class="db-empty-box">
                            「{{ selectedEventTab }}」尚未設定循環賽（預賽）分組與抽籤。
                            <div style="margin-top: 10px;">
                                <button @click="goToDrawSettings" class="btn-primary" type="button">
                                    ⚙️ 前往設定「{{ selectedEventTab }}」分組與抽籤
                                </button>
                            </div>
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
                                            {{ selectedPoolFilter === pool.poolId ? '已篩選（再點取消）' : `${pool.teams.length} 隊` }}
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
                                            <span class="entry-team-name">
                                                {{ m.teamA }} <span class="vs">VS</span> {{ m.teamB }}
                                            </span>
                                        </div>
                                        <div class="entry-meta-line">
                                            <span>場次 #{{ idx + 1 }}</span>
                                            <span>・{{ m.round }}</span>
                                            <span v-if="isDrawnMatchFinished(m, 'PRELIM')" class="entry-finished-note">
                                                🔒 已完賽（已鎖定，不可重複排場）
                                            </span>
                                        </div>
                                    </div>

                                    <div class="entry-actions">
                                        <button @click="dispatchDrawnMatchToCourt(m, null, 'PRELIM')"
                                                :disabled="isDrawnMatchFinished(m, 'PRELIM')"
                                                class="btn-dispatch-pair"
                                                type="button"
                                                title="整場對戰直接帶入目標場地">
                                            {{
                                                isDrawnMatchFinished(m, 'PRELIM')
                                                    ? '🔒 已完賽鎖定'
                                                    : '⚡ 整場帶入目標場地'
                                            }}
                                        </button>
                                        <button @click="addDrawnMatchToWaitingQueue(m, 'PRELIM')"
                                                :disabled="isDrawnMatchFinished(m, 'PRELIM')"
                                                class="btn-queue-mini"
                                                type="button"
                                                title="加入左側賽程點單等待區">
                                            +加入等待區
                                        </button>
                                    </div>
                                </div>
                            </div>
                        </template>
                    </template>

                    <template v-else-if="stageTab === 'knockout'">
                        <div v-if="poolStandingsByCategory.length === 0" class="db-empty-box">
                            「{{ selectedEventTab }}」尚無預賽分組資料，請先完成預賽抽籤並累積完賽紀錄。
                        </div>

                        <template v-else>
                            <div class="knockout-toolbar">
                                <div class="rule-summary-tags">
                                    <span class="rule-chip">
                                        後端設定晉級配額：<strong>共 {{ activePlayoffRule.totalConfiguredQuota }} 隊</strong>
                                    </span>
                                    <span class="rule-chip mode-chip">
                                        對戰產生方式：<strong>{{ activePlayoffRule.placementModeLabel }}</strong>
                                    </span>
                                </div>

                                <button @click="generatePlayoffDraw"
                                        :disabled="isGeneratingPlayoff"
                                        class="btn-draw-playoff"
                                        type="button">
                                    {{ isGeneratingPlayoff ? '⏳ 產生並同步中...' : '🎲 依勾選隊伍抽籤複賽對戰' }}
                                </button>
                            </div>

                            <div class="standings-grid">
                                <div v-for="group in poolStandingsByCategory" :key="group.poolId" class="standings-card">
                                    <div class="standings-title">
                                        <span>{{ group.poolName }} 預賽戰績</span>
                                        <span class="quota-hint">設定取 {{ group.advanceQuota }} 隊</span>
                                    </div>
                                    <table class="mini-standings-table">
                                        <thead>
                                            <tr>
                                                <th>勾選</th>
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
                                                <td>
                                                    <input type="checkbox"
                                                           :value="row.teamName"
                                                           v-model="selectedPlayoffTeams" />
                                                </td>
                                                <td>
                                                    #{{ row.rank }}
                                                    <span v-if="row.isConfiguredAdvancer" class="quota-tag">晉級線</span>
                                                </td>
                                                <td class="team-bold">{{ row.teamName }}</td>
                                                <td>{{ row.wins }}W - {{ row.losses }}L</td>
                                                <td>{{ row.setDiff >= 0 ? `+${row.setDiff}` : row.setDiff }}</td>
                                                <td>{{ row.pointDiff >= 0 ? `+${row.pointDiff}` : row.pointDiff }}</td>
                                            </tr>
                                        </tbody>
                                    </table>
                                </div>
                            </div>

                            <div class="selected-pool-summary">
                                <strong>已勾選晉級隊伍（{{ selectedPlayoffTeams.length }} 隊）：</strong>
                                <span>{{ selectedPlayoffTeams.length > 0 ? selectedPlayoffTeams.join('、') : '尚未勾選' }}</span>
                            </div>

                            <div v-if="currentPlayoffMatches.length > 0" class="registered-entries-list">
                                <div v-for="(pm, pIdx) in currentPlayoffMatches"
                                     :key="pm.playoffMatchId"
                                     class="entry-row-card"
                                     :class="{ 'is-finished-card': isDrawnMatchFinished(pm, 'PLAYOFF') }">
                                    <div class="entry-info">
                                        <div class="entry-title-line">
                                            <span class="entry-cat-badge playoff-badge">複賽</span>
                                            <span class="entry-team-name">
                                                {{ pm.teamA }} <span class="vs">VS</span> {{ pm.teamB }}
                                            </span>
                                        </div>
                                        <div class="entry-meta-line">
                                            <span>複賽對戰 #{{ pIdx + 1 }}</span>
                                            <span>・{{ selectedEventTab }}</span>
                                            <span v-if="isDrawnMatchFinished(pm, 'PLAYOFF')" class="entry-finished-note">
                                                🔒 已完賽（已鎖定，不可重複排場）
                                            </span>
                                        </div>
                                    </div>

                                    <div class="entry-actions">
                                        <button @click="dispatchDrawnMatchToCourt(pm, null, 'PLAYOFF')"
                                                :disabled="isDrawnMatchFinished(pm, 'PLAYOFF')"
                                                class="btn-dispatch-pair"
                                                type="button">
                                            {{
                                                isDrawnMatchFinished(pm, 'PLAYOFF')
                                                    ? '🔒 已完賽鎖定'
                                                    : '⚡ 整場帶入目標場地'
                                            }}
                                        </button>
                                        <button @click="addDrawnMatchToWaitingQueue(pm, 'PLAYOFF')"
                                                :disabled="isDrawnMatchFinished(pm, 'PLAYOFF')"
                                                class="btn-queue-mini"
                                                type="button">
                                            +加入等待區
                                        </button>
                                    </div>
                                </div>
                            </div>
                        </template>
                    </template>

                    <template v-else>
                        <div v-if="entriesLoadError" class="db-empty-box error">
                            {{ entriesLoadError }}
                        </div>

                        <div v-else-if="isLoadingEntries" class="db-empty-box">
                            正在從資料庫載入已報名組別...
                        </div>

                        <div v-else-if="filteredRegisteredEntries.length === 0" class="db-empty-box">
                            目前「{{ selectedEventTab }}」尚無已報名資料，可點上方「📝 前往報名首頁 ↗」新增報名。
                        </div>

                        <div v-else class="registered-entries-list">
                            <div v-for="entry in filteredRegisteredEntries"
                                 :key="entry.entryId"
                                 class="entry-row-card">
                                <div class="entry-info">
                                    <div class="entry-title-line">
                                        <span class="entry-cat-badge">{{ entry.eventCategory }}</span>
                                        <span class="entry-team-name">{{ entry.displayTeamName }}</span>
                                    </div>
                                    <div class="entry-meta-line">
                                        <span v-if="entry.pairingCode">配對碼：<code>{{ entry.pairingCode }}</code></span>
                                        <span v-if="entry.gender">・性別：{{ entry.gender }}</span>
                                        <span v-if="entry.skillLevel">・程度：{{ entry.skillLevel }}</span>
                                        <span v-if="entry.eventCategory && entry.eventCategory.includes('雙')"
                                              class="pair-status-tag"
                                              :class="entry.matchedPartnerName ? 'paired' : 'unpaired'">
                                            {{ entry.matchedPartnerName ? '已配對搭檔' : '尚待配對' }}
                                        </span>
                                    </div>
                                </div>

                                <div class="entry-actions">
                                    <button @click="dispatchEntryToCourt(entry, 'A')"
                                            class="btn-dispatch-a"
                                            type="button"
                                            title="直接帶入所選場地的 A 隊">
                                        帶入 A 隊
                                    </button>
                                    <button @click="dispatchEntryToCourt(entry, 'B')"
                                            class="btn-dispatch-b"
                                            type="button"
                                            title="直接帶入所選場地的 B 隊">
                                        帶入 B 隊
                                    </button>
                                    <button @click="selectEntryForWaitingQueue(entry, 'A')"
                                            class="btn-queue-mini"
                                            type="button"
                                            title="先放入等待池 A 隊">
                                        +池A
                                    </button>
                                    <button @click="selectEntryForWaitingQueue(entry, 'B')"
                                            class="btn-queue-mini"
                                            type="button"
                                            title="先放入等待池 B 隊">
                                        +池B
                                    </button>
                                </div>
                            </div>
                        </div>
                    </template>
                </div>
            </div>
        </section>

        <!-- 3 & 4. 賽程點單等待區 + 各場地運作與裁判指派總覽 -->
        <div class="manager-layout">
            <section class="queue-section">
                <div class="section-toggle-header" @click="isQueueSectionExpanded = !isQueueSectionExpanded">
                    <div class="section-title-group">
                        <h2>📥 賽程點單等待區</h2>
                        <span class="collapse-hint">{{ waitingMatches.length }} 場待排</span>
                    </div>
                    <button type="button"
                            class="btn-collapse-toggle"
                            @click.stop="isQueueSectionExpanded = !isQueueSectionExpanded">
                        {{ isQueueSectionExpanded ? '▲ 收折' : '▼ 展開' }}
                    </button>
                </div>

                <div v-if="isQueueSectionExpanded" class="section-body-mt">
                    <div v-if="waitingMatches.length === 0" class="empty-queue">
                        目前等待區無組別，可直接從上方組別賽程帶入場地，或加入等待區
                    </div>

                    <div v-for="(match, index) in waitingMatches" :key="match.id" class="queue-card">
                        <div class="queue-card-header">
                            <span class="match-meta">【{{ match.eventCategory }} · {{ match.round }}】ID: {{ match.id }}</span>
                            <button @click="removeWaitingMatch(index)" class="btn-delete-match" type="button">刪除</button>
                        </div>
                        <div class="match-vs">{{ match.teamA }} <span class="vs">VS</span> {{ match.teamB }}</div>

                        <div class="assign-actions">
                            <div class="assign-label">排入場地：</div>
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
                </div>
            </section>

            <section class="courts-section">
                <div class="section-toggle-header" @click="isCourtsSectionExpanded = !isCourtsSectionExpanded">
                    <div class="section-title-group">
                        <h2>🏟️ 各場地運作與裁判指派總覽</h2>
                        <span class="collapse-hint">{{ courts.length }} 個場地</span>
                    </div>
                    <button type="button"
                            class="btn-collapse-toggle"
                            @click.stop="isCourtsSectionExpanded = !isCourtsSectionExpanded">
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
                            <select v-model="court.assignedAdmin" class="admin-select">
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
                                📣 確認準備好（通知裁判開始）
                            </button>
                            <span v-if="court.isReadyForReferee && court.status === '準備中'" class="ready-badge">
                                ✅ 已通知裁判可開始比賽
                            </span>
                        </div>

                        <div class="court-footer">
                            <div class="footer-left">
                                <span>第 {{ court.currentSet }} 局</span>
                                <span class="status-live" :class="court.status">{{ court.status }}</span>
                            </div>

                            <div class="footer-right" v-if="court.status === '已結束'">
                                <button v-if="!court.isSaved" @click="saveMatchRecord(court)" class="btn-save-record" type="button">
                                    💾 儲存比賽紀錄
                                </button>
                                <span v-else class="saved-badge">✅ 已存入紀錄</span>
                            </div>
                        </div>
                    </div>
                </div>
            </section>
        </div>

        <!-- 5. 已完賽歷史紀錄庫 -->
        <section class="history-section">
            <div class="history-header section-toggle-header" @click="isHistorySectionExpanded = !isHistorySectionExpanded">
                <div class="section-title-group">
                    <div>
                        <h2>🏆 已完賽歷史紀錄庫 ({{ matchHistory.length }} 筆)</h2>
                        <p class="history-subtitle">所有已儲存的完賽成績皆保留於 Neon 資料庫（match_log），複賽戰績統計也會參考此紀錄</p>
                    </div>
                </div>

                <div class="history-controls" @click.stop>
                    <input v-if="isHistorySectionExpanded"
                           v-model="searchQuery"
                           type="text"
                           placeholder="🔍 搜尋選手、裁判或 match_id..."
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
                <div v-if="matchHistory.length === 0" class="empty-history">
                    目前尚無已儲存的比賽紀錄。當場地比賽「已結束」時，點擊右下角的「💾 儲存比賽紀錄」即可歸檔至 Neon！
                </div>

                <div v-else-if="filteredHistory.length === 0" class="empty-history">
                    找不到符合「{{ searchQuery }}」的比賽紀錄。
                </div>

                <div v-else class="table-responsive">
                    <table class="history-table">
                        <thead>
                            <tr>
                                <th>存檔時間</th>
                                <th>賽事代號 / 場地</th>
                                <th>對戰組合</th>
                                <th>最終局數 / 比分</th>
                                <th>勝方</th>
                                <th>耗時</th>
                                <th>執法裁判</th>
                                <th>操作</th>
                            </tr>
                        </thead>
                        <tbody>
                            <tr v-for="record in filteredHistory" :key="record.recordId">
                                <td class="time-col">{{ record.savedAt }}</td>
                                <td>
                                    <span class="badge">{{ record.matchId }}</span>
                                    <div class="court-sub">{{ record.courtName.split(' ')[0] }}</div>
                                </td>
                                <td class="teams-col">
                                    <span :class="{ 'winner-text': record.winner === record.teamA }">{{ record.teamA }}</span>
                                    <span class="vs-small">VS</span>
                                    <span :class="{ 'winner-text': record.winner === record.teamB }">{{ record.teamB }}</span>
                                </td>
                                <td class="score-col">
                                    <div class="set-score">{{ record.setA }} : {{ record.setB }} (局)</div>
                                    <div class="point-score">末局 {{ record.scoreA }} : {{ record.scoreB }}</div>
                                </td>
                                <td><span class="winner-badge">👑 {{ record.winner }}</span></td>
                                <td class="duration-col">{{ record.duration }}</td>
                                <td class="admin-col">{{ record.assignedAdmin }}</td>
                                <td><button @click="deleteHistoryRecord(record.recordId)" class="btn-delete-row" type="button">刪除</button></td>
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
    </div>
</template>

<style scoped>
    .manager-container {
        max-width: 1300px;
        margin: 20px auto;
        padding: 25px;
        background: #f1f5f9;
        border-radius: 16px;
        font-family: sans-serif;
    }

    .header {
        text-align: center;
        margin-bottom: 18px;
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

    .section-title-group {
        display: flex;
        align-items: center;
        flex-wrap: wrap;
        gap: 10px;
    }

    .section-body-mt {
        margin-top: 14px;
    }

    .collapse-hint {
        font-size: 12px;
        color: #64748b;
        background: #f1f5f9;
        padding: 3px 9px;
        border-radius: 999px;
    }

    .header-right-controls {
        display: flex;
        align-items: center;
        flex-wrap: wrap;
        gap: 10px;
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
        white-space: nowrap;
    }

        .btn-collapse-toggle:hover {
            background: #e2e8f0;
            color: #0f172a;
        }

    .top-toolbar {
        background: white;
        padding: 14px 20px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
        margin-bottom: 20px;
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 12px;
    }

    .toolbar-item {
        display: flex;
        align-items: center;
        gap: 10px;
        color: #1e293b;
    }

    .toolbar-select {
        padding: 6px 12px;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        font-size: 14px;
        font-weight: bold;
        background: #f8fafc;
        color: #0f172a;
    }

    .toolbar-hint {
        font-size: 12px;
        color: #64748b;
    }

    .toolbar-actions {
        display: flex;
        gap: 10px;
        flex-wrap: wrap;
    }

    .btn-draw-settings {
        background: #7c3aed;
        color: white;
        border: none;
        padding: 8px 14px;
        border-radius: 8px;
        font-size: 13px;
        font-weight: bold;
        cursor: pointer;
    }

        .btn-draw-settings:hover {
            background: #6d28d9;
        }

    .btn-registration-home {
        background: #2563eb;
        color: white;
        border: none;
        padding: 8px 14px;
        border-radius: 8px;
        font-size: 13px;
        font-weight: bold;
        cursor: pointer;
    }

        .btn-registration-home:hover {
            background: #1d4ed8;
        }

    .btn-clear-groups {
        background: #ef4444;
        color: white;
        border: none;
        padding: 8px 14px;
        border-radius: 8px;
        font-size: 13px;
        font-weight: bold;
        cursor: pointer;
    }

        .btn-clear-groups:hover {
            background: #dc2626;
        }

    .qr-share-section {
        background: white;
        padding: 18px 20px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
        margin-bottom: 24px;
    }

    .qr-section-header {
        margin-bottom: 0;
    }

        .qr-section-header:not(:last-child) {
            margin-bottom: 16px;
        }

        .qr-section-header h2 {
            margin: 0;
            font-size: 18px;
            color: #1e293b;
        }

    .origin-editor {
        display: flex;
        align-items: center;
        gap: 8px;
        font-size: 13px;
        color: #334155;
        font-weight: bold;
    }

    .origin-input {
        width: 240px;
        font-family: monospace;
        font-size: 13px;
    }

    .qr-cards-grid {
        display: grid;
        grid-template-columns: 1fr 1fr;
        gap: 20px;
    }

    .qr-card {
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        border-radius: 12px;
        padding: 16px;
    }

    .qr-card-top {
        display: flex;
        justify-content: space-between;
        align-items: flex-start;
        gap: 10px;
        margin-bottom: 12px;
    }

        .qr-card-top h3 {
            margin: 0 0 4px 0;
            font-size: 16px;
            color: #0f172a;
        }

    .qr-desc {
        margin: 0;
        font-size: 12px;
        color: #64748b;
    }

    .qr-badge {
        padding: 3px 8px;
        border-radius: 6px;
        font-size: 12px;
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

    .qr-body {
        display: flex;
        align-items: center;
        gap: 16px;
        flex-wrap: wrap;
    }

    .qr-canvas {
        width: 132px;
        height: 132px;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        background: #ffffff;
        flex-shrink: 0;
    }

    .qr-link-box {
        flex: 1;
        min-width: 200px;
        display: flex;
        flex-direction: column;
        gap: 10px;
    }

    .qr-url-input {
        font-family: monospace;
        font-size: 13px;
        background: #ffffff;
        color: #0f172a;
    }

    .qr-btn-row {
        display: flex;
        gap: 8px;
        flex-wrap: wrap;
    }

    .btn-open-link {
        display: inline-flex;
        align-items: center;
        justify-content: center;
        background: #0f172a;
        color: white;
        text-decoration: none;
        padding: 6px 12px;
        border-radius: 6px;
        font-size: 13px;
        font-weight: bold;
    }

        .btn-open-link:hover {
            background: #1e293b;
        }

    .registration-section {
        background: white;
        padding: 18px 20px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
        margin-bottom: 24px;
    }

        .registration-section h2 {
            margin: 0;
            font-size: 18px;
            color: #1e293b;
        }

    .reg-grid-db {
        display: grid;
        grid-template-columns: 1fr 2.2fr;
        gap: 20px;
        margin-top: 15px;
    }

    .reg-card {
        background: #f8fafc;
        padding: 15px;
        border-radius: 8px;
        border: 1px solid #e2e8f0;
    }

        .reg-card h3 {
            margin-top: 0;
            font-size: 15px;
            color: #334155;
            margin-bottom: 8px;
        }

    .db-reg-header {
        display: flex;
        justify-content: space-between;
        align-items: flex-start;
        flex-wrap: wrap;
        gap: 10px;
        margin-bottom: 10px;
    }

    .db-reg-sub {
        margin: 0;
        font-size: 12px;
        color: #64748b;
    }

    .header-mini-actions {
        display: flex;
        gap: 6px;
        flex-wrap: wrap;
    }

    .btn-draw-mini {
        background: #ede9fe;
        color: #5b21b6;
        border: 1px solid #c4b5fd;
        padding: 5px 10px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

        .btn-draw-mini:hover {
            background: #ddd6fe;
        }

    .btn-timetable-mini {
        background: #ccfbf1;
        color: #0f766e;
        border: 1px solid #5eead4;
        padding: 5px 10px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

        .btn-timetable-mini:hover {
            background: #99f6e4;
        }

    .btn-refresh-db {
        background: #e2e8f0;
        color: #1e293b;
        border: 1px solid #cbd5e1;
        padding: 5px 10px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
        white-space: nowrap;
    }

        .btn-refresh-db:hover:not(:disabled) {
            background: #cbd5e1;
        }

    .category-tabs {
        display: flex;
        flex-wrap: wrap;
        gap: 6px;
        margin-bottom: 10px;
    }

    .category-tab-btn {
        background: #ffffff;
        color: #475569;
        border: 1px solid #cbd5e1;
        padding: 6px 11px;
        border-radius: 999px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
        display: inline-flex;
        align-items: center;
        gap: 5px;
        transition: all 0.15s;
    }

        .category-tab-btn:hover {
            border-color: #3b82f6;
            color: #1d4ed8;
        }

        .category-tab-btn.active {
            background: #2563eb;
            color: #ffffff;
            border-color: #2563eb;
        }

    .tab-count {
        background: rgba(15, 23, 42, 0.12);
        padding: 1px 6px;
        border-radius: 999px;
        font-size: 11px;
    }

    .category-tab-btn.active .tab-count {
        background: rgba(255, 255, 255, 0.25);
    }

    .drawn-badge {
        background: #16a34a;
        color: #ffffff;
        padding: 1px 6px;
        border-radius: 999px;
        font-size: 10px;
    }

    .sub-mode-bar {
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 8px;
        margin-bottom: 10px;
    }

    .mode-switch-group {
        display: flex;
        gap: 6px;
        flex-wrap: wrap;
    }

    .mode-btn {
        background: #ffffff;
        color: #475569;
        border: 1px solid #cbd5e1;
        padding: 5px 10px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

        .mode-btn.active {
            background: #0f172a;
            color: #ffffff;
            border-color: #0f172a;
        }

    .mini-pools-strip {
        display: grid;
        grid-template-columns: repeat(auto-fill, minmax(180px, 1fr));
        gap: 8px;
        margin-bottom: 10px;
    }

    .mini-pool-box {
        background: #ffffff;
        border: 1px solid #ddd6fe;
        border-radius: 8px;
        padding: 8px 10px;
        text-align: left;
        cursor: pointer;
        transition: all 0.15s;
    }

        .mini-pool-box:hover {
            border-color: #8b5cf6;
            background: #faf5ff;
        }

        .mini-pool-box.active {
            border: 2px solid #7c3aed;
            background: #f5f3ff;
            box-shadow: 0 0 0 2px rgba(124, 58, 237, 0.12);
        }

    .mini-pool-head {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 6px;
        font-size: 12px;
        font-weight: bold;
        color: #5b21b6;
        margin-bottom: 3px;
    }

    .mini-pool-count {
        font-size: 11px;
        color: #6d28d9;
    }

    .mini-pool-names {
        font-size: 12px;
        color: #334155;
        line-height: 1.4;
    }

    .knockout-toolbar {
        display: flex;
        align-items: center;
        justify-content: space-between;
        flex-wrap: wrap;
        gap: 10px;
        background: #ffffff;
        border: 1px solid #e2e8f0;
        border-radius: 8px;
        padding: 10px 12px;
        margin-bottom: 12px;
    }

    .rule-summary-tags {
        display: flex;
        align-items: center;
        flex-wrap: wrap;
        gap: 8px;
    }

    .rule-chip {
        background: #f1f5f9;
        color: #1e293b;
        border: 1px solid #cbd5e1;
        padding: 4px 10px;
        border-radius: 999px;
        font-size: 12px;
    }

        .rule-chip.mode-chip {
            background: #f5f3ff;
            color: #5b21b6;
            border-color: #ddd6fe;
        }

    .btn-draw-playoff {
        background: #7c3aed;
        color: #ffffff;
        border: none;
        padding: 7px 14px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

        .btn-draw-playoff:hover:not(:disabled) {
            background: #6d28d9;
        }

        .btn-draw-playoff:disabled {
            background: #cbd5e1;
            color: #64748b;
            cursor: not-allowed;
        }

    .standings-grid {
        display: grid;
        grid-template-columns: repeat(auto-fill, minmax(240px, 1fr));
        gap: 10px;
        margin-bottom: 10px;
    }

    .standings-card {
        background: #ffffff;
        border: 1px solid #e2e8f0;
        border-radius: 8px;
        padding: 10px;
    }

    .standings-title {
        display: flex;
        justify-content: space-between;
        align-items: center;
        font-size: 13px;
        font-weight: bold;
        color: #1e3a8a;
        margin-bottom: 6px;
    }

    .quota-hint {
        font-size: 11px;
        background: #ede9fe;
        color: #5b21b6;
        padding: 2px 7px;
        border-radius: 999px;
    }

    .mini-standings-table {
        width: 100%;
        border-collapse: collapse;
        font-size: 12px;
    }

        .mini-standings-table th,
        .mini-standings-table td {
            padding: 4px 5px;
            border-bottom: 1px solid #f1f5f9;
            text-align: left;
        }

    .quota-highlight-row {
        background: #faf5ff;
    }

    .quota-tag {
        display: inline-block;
        margin-left: 3px;
        padding: 0 5px;
        border-radius: 4px;
        background: #ddd6fe;
        color: #4c1d95;
        font-size: 10px;
        font-weight: bold;
    }

    .team-bold {
        font-weight: bold;
        color: #0f172a;
    }

    .selected-pool-summary {
        background: #f5f3ff;
        border: 1px solid #ddd6fe;
        border-radius: 8px;
        padding: 8px 12px;
        font-size: 12px;
        color: #4c1d95;
        margin-bottom: 10px;
    }

    .playoff-badge {
        background: #fef3c7;
        color: #b45309;
    }

    .dispatch-control-bar {
        display: flex;
        flex-wrap: wrap;
        gap: 10px;
        align-items: center;
        background: #ffffff;
        padding: 10px 12px;
        border-radius: 8px;
        border: 1px solid #e2e8f0;
        margin-bottom: 12px;
    }

    .dispatch-field {
        display: flex;
        align-items: center;
        gap: 6px;
        font-size: 12px;
        font-weight: bold;
        color: #334155;
    }

        .dispatch-field.search-field {
            flex: 1;
            min-width: 180px;
        }

    .compact-select {
        width: auto;
        min-width: 145px;
        padding: 5px 8px;
        font-size: 13px;
    }

    .compact-input {
        padding: 5px 10px;
        font-size: 13px;
    }

    .draft-queue-bar {
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 8px;
        background: #eff6ff;
        border: 1px solid #bfdbfe;
        padding: 8px 12px;
        border-radius: 8px;
        margin-bottom: 12px;
        font-size: 13px;
        color: #1e3a8a;
    }

    .draft-pair-info {
        display: flex;
        align-items: center;
        flex-wrap: wrap;
        gap: 6px;
    }

    .draft-pair-actions {
        display: flex;
        gap: 6px;
    }

    .btn-sm {
        width: auto;
        margin-top: 0;
        padding: 5px 10px;
        font-size: 12px;
    }

    .btn-clear-draft {
        background: #e2e8f0;
        color: #475569;
        border: none;
        padding: 5px 8px;
        border-radius: 6px;
        font-size: 12px;
        cursor: pointer;
    }

    .db-empty-box {
        background: #ffffff;
        border: 1px dashed #cbd5e1;
        border-radius: 8px;
        padding: 20px;
        text-align: center;
        color: #64748b;
        font-size: 13px;
    }

        .db-empty-box.error {
            color: #dc2626;
            border-color: #fecaca;
            background: #fef2f2;
        }

    .registered-entries-list {
        display: flex;
        flex-direction: column;
        gap: 8px;
        max-height: 320px;
        overflow-y: auto;
        padding-right: 4px;
    }

    .entry-row-card {
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 10px;
        background: #ffffff;
        border: 1px solid #e2e8f0;
        border-radius: 8px;
        padding: 10px 12px;
    }

        .entry-row-card:hover {
            border-color: #93c5fd;
        }

        .entry-row-card.is-finished-card {
            background: #f1f5f9;
            border-color: #cbd5e1;
            opacity: 0.75;
        }

    .entry-finished-note {
        color: #475569;
        font-weight: bold;
    }

    .entry-title-line {
        display: flex;
        align-items: center;
        gap: 8px;
        margin-bottom: 4px;
    }

    .entry-cat-badge {
        background: #ede9fe;
        color: #5b21b6;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 11px;
        font-weight: bold;
    }

    .entry-team-name {
        font-size: 15px;
        font-weight: bold;
        color: #0f172a;
    }

    .entry-meta-line {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: 6px;
        font-size: 12px;
        color: #64748b;
    }

    .pair-status-tag {
        padding: 1px 6px;
        border-radius: 4px;
        font-size: 11px;
        font-weight: bold;
    }

        .pair-status-tag.paired {
            background: #dcfce7;
            color: #15803d;
        }

        .pair-status-tag.unpaired {
            background: #fef3c7;
            color: #b45309;
        }

    .entry-actions {
        display: flex;
        align-items: center;
        gap: 6px;
        flex-wrap: wrap;
    }

    .btn-dispatch-pair {
        background: #16a34a;
        color: white;
        border: none;
        padding: 6px 11px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

        .btn-dispatch-pair:hover:not(:disabled) {
            background: #15803d;
        }

        .btn-dispatch-pair:disabled {
            background: #94a3b8;
            color: #ffffff;
            cursor: not-allowed;
        }

    .btn-dispatch-a {
        background: #2563eb;
        color: white;
        border: none;
        padding: 6px 10px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

        .btn-dispatch-a:hover {
            background: #1d4ed8;
        }

    .btn-dispatch-b {
        background: #0d9488;
        color: white;
        border: none;
        padding: 6px 10px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

        .btn-dispatch-b:hover {
            background: #0f766e;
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

        .btn-queue-mini:hover:not(:disabled) {
            background: #e2e8f0;
        }

        .btn-queue-mini:disabled {
            opacity: 0.5;
            cursor: not-allowed;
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
        font-size: 14px;
        background: white;
        width: 100%;
        box-sizing: border-box;
    }

    .btn-primary {
        background: #3b82f6;
        color: white;
        border: none;
        padding: 6px 14px;
        border-radius: 6px;
        cursor: pointer;
        font-weight: bold;
        white-space: nowrap;
    }

    .btn-success {
        background: #22c55e;
        color: white;
        border: none;
        padding: 8px 14px;
        border-radius: 6px;
        cursor: pointer;
        font-weight: bold;
        width: 100%;
        margin-top: 5px;
    }

    .current-list-preview {
        margin-top: 10px;
    }

    .preview-title {
        font-size: 12px;
        color: #64748b;
        font-weight: bold;
        display: block;
        margin-bottom: 6px;
    }

    .admin-chips {
        display: flex;
        flex-wrap: wrap;
        gap: 6px;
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
        color: white;
        border: none;
        border-radius: 50%;
        width: 16px;
        height: 16px;
        font-size: 10px;
        cursor: pointer;
        display: flex;
        align-items: center;
        justify-content: center;
        padding: 0;
    }

    .manager-layout {
        display: grid;
        grid-template-columns: 1fr 2fr;
        gap: 24px;
        margin-bottom: 24px;
    }

    .queue-section {
        background: white;
        padding: 18px 20px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
        height: fit-content;
    }

        .queue-section h2 {
            margin: 0;
            font-size: 18px;
            color: #1e293b;
        }

    .empty-queue {
        color: #94a3b8;
        text-align: center;
        padding: 20px;
        font-size: 14px;
    }

    .queue-card {
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        padding: 12px;
        border-radius: 8px;
        margin-bottom: 12px;
    }

    .queue-card-header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        margin-bottom: 4px;
    }

    .match-meta {
        font-size: 12px;
        color: #64748b;
        font-weight: bold;
    }

    .btn-delete-match {
        background: #fee2e2;
        color: #ef4444;
        border: none;
        padding: 2px 6px;
        border-radius: 4px;
        font-size: 11px;
        cursor: pointer;
        font-weight: bold;
    }

    .match-vs {
        font-weight: bold;
        font-size: 15px;
        color: #1e293b;
        margin-bottom: 10px;
    }

    .vs {
        color: #ef4444;
        font-size: 12px;
        margin: 0 4px;
    }

    .assign-actions {
        display: flex;
        flex-direction: column;
        gap: 6px;
    }

    .assign-label {
        font-size: 12px;
        color: #475569;
    }

    .btn-group {
        display: flex;
        flex-wrap: wrap;
        gap: 4px;
    }

    .btn-assign {
        background-color: #3b82f6;
        color: white;
        border: none;
        padding: 5px 8px;
        border-radius: 6px;
        font-size: 12px;
        cursor: pointer;
        flex: 1 1 22%;
    }

    .courts-section {
        background: white;
        padding: 18px 20px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
    }

        .courts-section h2 {
            margin: 0;
            font-size: 18px;
            color: #1e293b;
        }

    .courts-grid {
        display: flex;
        flex-direction: column;
        gap: 16px;
    }

    .court-card {
        background: #f8fafc;
        padding: 18px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.04);
        border-left: 5px solid #3b82f6;
        transition: all 0.2s;
    }

        .court-card.card-finished {
            border-left-color: #ef4444;
            background: #fffafb;
        }

    .court-header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 8px;
        margin-bottom: 10px;
        font-weight: bold;
    }

    .header-right {
        display: flex;
        align-items: center;
        flex-wrap: wrap;
        gap: 8px;
    }

    .event-pill {
        background: #ede9fe;
        color: #5b21b6;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
    }

    .badge {
        background: #e2e8f0;
        color: #475569;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
    }

    .court-timer {
        font-size: 13px;
        font-family: monospace;
        font-weight: bold;
        color: #0284c7;
        background: #e0f2fe;
        padding: 2px 6px;
        border-radius: 4px;
    }

    .admin-assign-box {
        display: flex;
        align-items: center;
        gap: 8px;
        margin-bottom: 12px;
        background: #ffffff;
        padding: 8px;
        border-radius: 6px;
        border: 1px solid #e2e8f0;
    }

        .admin-assign-box label {
            font-size: 13px;
            font-weight: bold;
            color: #0f172a;
        }

    .admin-select {
        flex: 1;
        padding: 4px 8px;
        border-radius: 6px;
        border: 1px solid #cbd5e1;
        font-size: 13px;
        background: white;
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

        .team-input-group label {
            width: 40px;
            font-weight: bold;
            color: #475569;
            font-size: 14px;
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
        font-weight: bold;
        font-size: 16px;
        color: #0f172a;
        width: 50px;
        text-align: right;
    }

    .court-ready-bar {
        display: flex;
        align-items: center;
        flex-wrap: wrap;
        gap: 10px;
        margin-bottom: 10px;
        padding-top: 4px;
    }

    .btn-ready-referee {
        background: #0ea5e9;
        color: white;
        border: none;
        padding: 6px 12px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
    }

        .btn-ready-referee:hover {
            background: #0284c7;
        }

    .ready-badge {
        background: #e0f2fe;
        color: #0369a1;
        font-size: 12px;
        font-weight: bold;
        padding: 4px 10px;
        border-radius: 6px;
    }

    .court-footer {
        display: flex;
        justify-content: space-between;
        align-items: center;
        font-size: 12px;
        color: #64748b;
        border-top: 1px solid #e2e8f0;
        padding-top: 10px;
        min-height: 28px;
    }

    .footer-left {
        display: flex;
        align-items: center;
        gap: 10px;
    }

    .status-live {
        font-weight: bold;
        padding: 3px 8px;
        border-radius: 4px;
        background: #cbd5e1;
        color: #334155;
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
        color: white;
        border: none;
        padding: 5px 12px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: bold;
        cursor: pointer;
        box-shadow: 0 2px 4px rgba(245, 158, 11, 0.3);
    }

        .btn-save-record:hover {
            background: #d97706;
        }

    .saved-badge {
        color: #16a34a;
        font-weight: bold;
        font-size: 12px;
        background: #dcfce7;
        padding: 4px 10px;
        border-radius: 6px;
    }

    .history-section {
        background: white;
        padding: 20px 22px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
        margin-bottom: 24px;
    }

    .history-header {
        margin-bottom: 0;
    }

        .history-header:not(:last-child) {
            margin-bottom: 18px;
            border-bottom: 2px solid #f1f5f9;
            padding-bottom: 14px;
        }

        .history-header h2 {
            margin: 0 0 4px 0;
            font-size: 18px;
            color: #1e293b;
        }

    .history-subtitle {
        margin: 0;
        font-size: 13px;
        color: #64748b;
    }

    .history-controls {
        display: flex;
        gap: 10px;
        align-items: center;
        flex-wrap: wrap;
    }

    .search-input {
        padding: 8px 14px;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        font-size: 14px;
        width: 260px;
        outline: none;
    }

    .btn-clear-all {
        background: #f1f5f9;
        color: #ef4444;
        border: 1px solid #fecaca;
        padding: 8px 12px;
        border-radius: 8px;
        font-size: 13px;
        cursor: pointer;
        font-weight: bold;
    }

    .empty-history {
        text-align: center;
        padding: 30px;
        color: #94a3b8;
        font-size: 14px;
        background: #f8fafc;
        border-radius: 8px;
        border: 1px dashed #cbd5e1;
    }

    .table-responsive {
        overflow-x: auto;
    }

    .history-table {
        width: 100%;
        border-collapse: collapse;
        font-size: 14px;
        text-align: left;
    }

        .history-table th {
            background: #f8fafc;
            color: #475569;
            font-weight: bold;
            padding: 12px;
            border-bottom: 2px solid #e2e8f0;
            white-space: nowrap;
        }

        .history-table td {
            padding: 12px;
            border-bottom: 1px solid #f1f5f9;
            vertical-align: middle;
        }

    .time-col {
        font-size: 12px;
        color: #64748b;
        font-family: monospace;
        white-space: nowrap;
    }

    .court-sub {
        font-size: 11px;
        color: #64748b;
        margin-top: 2px;
    }

    .teams-col {
        font-weight: bold;
        color: #1e293b;
    }

    .winner-text {
        color: #d97706;
        text-decoration: underline;
    }

    .vs-small {
        color: #94a3b8;
        font-size: 11px;
        margin: 0 6px;
        font-weight: normal;
    }

    .set-score {
        font-weight: bold;
        color: #0f172a;
    }

    .point-score {
        font-size: 12px;
        color: #64748b;
    }

    .winner-badge {
        background: #fef3c7;
        color: #b45309;
        padding: 4px 8px;
        border-radius: 6px;
        font-weight: bold;
        font-size: 12px;
        white-space: nowrap;
    }

    .duration-col {
        font-family: monospace;
        color: #0284c7;
        font-weight: bold;
    }

    .admin-col {
        font-size: 13px;
        color: #475569;
    }

    .btn-delete-row {
        background: transparent;
        color: #ef4444;
        border: 1px solid #fca5a5;
        padding: 4px 8px;
        border-radius: 4px;
        font-size: 12px;
        cursor: pointer;
    }

        .btn-delete-row:hover {
            background: #ef4444;
            color: white;
        }

    @media (max-width: 900px) {
        .qr-cards-grid,
        .reg-grid-db,
        .manager-layout {
            grid-template-columns: 1fr;
        }
    }
</style>