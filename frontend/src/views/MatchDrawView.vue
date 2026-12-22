<script setup>
import { ref, computed, onMounted, watch } from 'vue'
import { useRouter } from 'vue-router'
import * as XLSX from 'xlsx'
import ScheduleTimetableModal from '../components/ScheduleTimetableModal.vue'

const router = useRouter()
const hubUrl = import.meta.env.VITE_HUB_URL || 'http://localhost:5190/scoreHub'
const apiBaseUrl = hubUrl.replace(/\/scoreHub\/?$/i, '')

const STORAGE_DRAW_KEY = 'tournament_draw_groups_v1'
const STORAGE_TIMETABLE_KEY = 'tournament_saved_timetables_v1'
const DEFAULT_CATEGORIES = ['男子單打', '女子單打', '男子雙打', '女子雙打', '混合雙打']
const DOUBLES_CATEGORIES = ['男子雙打', '女子雙打', '混合雙打']

const PLAYER_COLORS = [
          '#0b4f6c',
          '#d90429',
          '#b45309',
          '#5b21b6',
          '#0f766e',
          '#334155'
]

const registeredEntries = ref([])
const registrationsRoster = ref([])
const matchHistory = ref([])
const isLoading = ref(false)
const isSavingDraw = ref(false)
const isRefreshingPlayoff = ref(false)
const isExportingImage = ref(false)
const loadError = ref('')

const selectedCategory = ref('男子雙打')
const poolCount = ref(1)
const roundMode = ref('single')
const roundLabel = ref('預賽 / 小組賽')

const poolAdvanceMap = ref({})
const playoffSeedCount = ref(0)
const playoffPlacementMode = ref('random_draw')
const drawnSeedKeys = ref([])
const drawnSlotOrderKeys = ref([])

const drawConfigsByCategory = ref({})
const statusMessage = ref('')
const isTimetableOpen = ref(false)
const timetableSyncNonce = ref(0)

const rosterModalOpen = ref(false)
const modalActiveTab = ref('pair') // 'pair' | 'add' | 'roster'
const modalActiveCategory = ref('男子雙打')
const quickPairTargets = ref({})
const rosterSearchKeyword = ref('')
const rosterGenderFilter = ref('all')
const isActionSubmitting = ref(false)
const modalFeedback = ref({ type: '', text: '' })

const quickAddForm = ref({
          selectedPlayerKey: '',
          name: '',
          gender: '男',
          skillLevel: 10,
          targetCategories: ['男子雙打'],
          partnerCode: ''
})

const toPositiveIntOrNull = (val) => {
          if (val === undefined || val === null) return null
          const str = String(val).trim()
          if (!/^\d+$/.test(str)) return null
          const num = Number(str)
          return Number.isSafeInteger(num) && num > 0 ? num : null
}

const isSinglesCategory = (cat) => {
          const s = String(cat || '').trim()
          return s === '男子單打' || s === '女子單打' || s.includes('單打')
}

const isCurrentModalSingles = computed(() => isSinglesCategory(modalActiveCategory.value))
const currentConfig = computed(() => drawConfigsByCategory.value[selectedCategory.value] || null)

const normalizeGender = (val) => {
          const s = String(val ?? '').trim().toLowerCase()
          if (!s) return ''
          if (s === '女' || s === 'f' || s === 'female' || s === 'woman' || s === 'girl') return '女'
          if (s === '男' || s === 'm' || s === 'male' || s === 'man' || s === 'boy') return '男'
          return String(val).trim()
}

const normalizePlayerNameKey = (name) => String(name || '').trim().toLowerCase()

const normalizePlayoffLabel = (raw, fallbackIdx) => {
          const s = String(raw || '').trim()
          const m = s.match(/複賽\s*(\d+)/)
          return m ? `複賽${m[1]}` : `複賽${fallbackIdx}`
}

const isPlaceholderParticipant = (name) => {
          const s = String(name || '').trim()
          if (!s) return true
          return (
            s === '待定' ||
            /^複賽\s*\d+\s*(勝方|負方|敗方)?$/i.test(s) ||
            /^(BYE|TBD|輪空|種子)$/i.test(s)
          )
}

const fetchRegistrationsRoster = async () => {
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
            } catch (err) {
              console.warn(`嘗試讀取 ${url} 失敗:`, err)
            }
          }
}

const registrationProfileByName = computed(() => {
          const map = new Map()
          registrationsRoster.value.forEach((row) => {
            const rawName = String(row?.name ?? row?.playerName ?? '').trim()
            if (!rawName) return
            const key = normalizePlayerNameKey(rawName)
            const rawGender = normalizeGender(row?.gender ?? row?.sex)
            const rawLevel = row?.skillLevel ?? row?.skill_level ?? row?.level
            const parsedLevel = rawLevel !== undefined && rawLevel !== null && String(rawLevel).trim() !== ''
              ? Number(rawLevel)
              : null
            const code = String(row?.pairingCode ?? row?.pairing_code ?? row?.partnerCode ?? '').trim()
            const prev = map.get(key)
            const categoriesSet = new Set(prev?.categories || [])
            if (Array.isArray(row?.entries)) {
              row.entries.forEach((en) => {
                const cat = String(en?.eventCategory ?? en?.event_category ?? '').trim()
                if (cat) categoriesSet.add(cat)
              })
            }
            map.set(key, {
              id: toPositiveIntOrNull(row?.id) ?? prev?.id ?? null,
              name: rawName,
              gender: rawGender || prev?.gender || '',
              skillLevel: Number.isFinite(parsedLevel) && parsedLevel > 0 ? parsedLevel : (prev?.skillLevel ?? null),
              pairingCode: code || prev?.pairingCode || '',
              categories: categoriesSet
            })
          })
          return map
})

const fetchMatchHistory = async () => {
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/history?t=${Date.now()}`, { cache: 'no-store' })
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            const data = await res.json()
            matchHistory.value = Array.isArray(data) ? data : []
          } catch (err) {
            console.warn('載入歷史完賽紀錄失敗:', err)
          }
}

const normalizeTeamKey = (name) => String(name || '').trim().toLowerCase()
const isKnockoutRoundLabel = (roundText) => {
          const r = String(roundText || '')
          return r.includes('複賽') || r.includes('決賽') || r.includes('準決賽')
}

const resolveWinnerFromRecord = (rec) => {
          if (!rec) return ''
          const explicitWinner = String(rec.winner || '').trim()
          if (explicitWinner && !isPlaceholderParticipant(explicitWinner)) {
            return explicitWinner
          }
          const setA = Number(rec.setA ?? 0)
          const setB = Number(rec.setB ?? 0)
          if (setA !== setB) {
            return setA > setB ? String(rec.teamA || '').trim() : String(rec.teamB || '').trim()
          }
          const scoreA = Number(rec.scoreA ?? 0)
          const scoreB = Number(rec.scoreB ?? 0)
          if (scoreA !== scoreB) {
            return scoreA > scoreB ? String(rec.teamA || '').trim() : String(rec.teamB || '').trim()
          }
          return ''
}

const findStageRecordForMatch = (matchItem, stageMode = 'auto') => {
          const a = normalizeTeamKey(matchItem?.teamA)
          const b = normalizeTeamKey(matchItem?.teamB)
          const cat = normalizeTeamKey(matchItem?.eventCategory || selectedCategory.value)

          const stageCandidates = (matchHistory.value || []).filter((rec) => {
            const recIsKnockout = isKnockoutRoundLabel(rec?.round)
            if (stageMode === 'prelim' && recIsKnockout) return false
            if (stageMode === 'playoff' && !recIsKnockout) return false
            const recCat = normalizeTeamKey(rec?.eventCategory)
            return !cat || !recCat || cat === recCat
          })
          if (stageCandidates.length === 0) return null

          const sorted = [...stageCandidates].sort((x, y) => Number(y.recordId || 0) - Number(x.recordId || 0))
          if (a && b) {
            const targetPair = [a, b].sort().join('__vs__')
            const exact = sorted.find((rec) => {
              const recA = normalizeTeamKey(rec?.teamA)
              const recB = normalizeTeamKey(rec?.teamB)
              return recA && recB && [recA, recB].sort().join('__vs__') === targetPair
            })
            if (exact) return exact
          }

          if (stageMode === 'playoff' && matchItem?.playoffNumber) {
            const targetCode = `複賽${Number(matchItem.playoffNumber)}`
            const byRound = sorted.find((rec) => normalizePlayoffLabel(rec?.round, 0) === targetCode)
            if (byRound) return byRound
          }

          return null
}

const buildOrientedScoreInfo = (rec, leftName, rightName) => {
          if (!rec) return null
          const recAKey = normalizeTeamKey(rec.teamA)
          const recBKey = normalizeTeamKey(rec.teamB)
          const leftKey = normalizeTeamKey(leftName)
          const rightKey = normalizeTeamKey(rightName)

          const rawA = Number(rec.scoreA ?? 0)
          const rawB = Number(rec.scoreB ?? 0)

          let scoreA = rawA
          let scoreB = rawB

          if (leftKey && rightKey && recAKey && recBKey) {
            if (recAKey === leftKey && recBKey === rightKey) {
              scoreA = rawA
              scoreB = rawB
            } else if (recAKey === rightKey && recBKey === leftKey) {
              scoreA = rawB
              scoreB = rawA
            }
          }

          const winner = resolveWinnerFromRecord(rec)
          const winnerKey = normalizeTeamKey(winner)
          let winnerSide = ''
          if (winnerKey) {
            if (winnerKey === leftKey) winnerSide = 'A'
            else if (winnerKey === rightKey) winnerSide = 'B'
            else if (scoreA !== scoreB) winnerSide = scoreA > scoreB ? 'A' : 'B'
          }

          return {
            scoreText: `${scoreA} : ${scoreB}`,
            compactScoreText: `${scoreA}:${scoreB}`,
            winner,
            winnerSide
          }
}

const getPrelimMatchScoreInfo = (matchItem) => {
          const rec = findStageRecordForMatch(matchItem, 'prelim')
          if (!rec) return null
          return buildOrientedScoreInfo(rec, matchItem?.teamA, matchItem?.teamB)
}

const getPlayoffMatchScoreInfo = (playoffItem, fallbackIdx = 0) => {
          const pNo = Number(playoffItem?.playoffNumber || fallbackIdx + 1) || (fallbackIdx + 1)
          const rec = findStageRecordForMatch(
            {
              teamA: playoffItem?.teamA,
              teamB: playoffItem?.teamB,
              eventCategory: playoffItem?.eventCategory || selectedCategory.value,
              playoffNumber: pNo
            },
            'playoff'
          )
          if (!rec) return null
          return buildOrientedScoreInfo(rec, playoffItem?.teamA, playoffItem?.teamB)
}

const getPoolLabel = (index) => `${'ABCDEFGHIJKLMNOPQRSTUVWXYZ'[index] || (index + 1)} 組`
const getPoolShortCode = (poolName, index) =>
          String(poolName || '').replace(/\s*組$/, '').trim() || ('ABCDEFGHIJKLMNOPQRSTUVWXYZ'[index] || `${index + 1}`)

const poolStandingsById = computed(() => {
          const cfg = currentConfig.value
          const map = {}
          if (!cfg || !Array.isArray(cfg.pools)) return map

          const allMatches = Array.isArray(cfg.matches) ? cfg.matches : []
          cfg.pools.forEach((pool, idx) => {
            const poolId = pool.poolId || `pool_${idx + 1}`
            const poolName = pool.poolName || getPoolLabel(idx)
            const teams = Array.isArray(pool.teams) ? pool.teams : []

            const stats = new Map()
            teams.forEach((t) => {
              const name = String(t.displayTeamName || '').trim()
              if (!name) return
              stats.set(normalizeTeamKey(name), {
                teamName: name,
                wins: 0,
                played: 0,
                setDiff: 0,
                pointDiff: 0
              })
            })

            const poolMatches = allMatches.filter(m => m.poolId === poolId || m.poolName === poolName)
            poolMatches.forEach((m) => {
              const rec = findStageRecordForMatch(m, 'prelim')
              if (!rec) return
              const keyA = normalizeTeamKey(rec.teamA || m.teamA)
              const keyB = normalizeTeamKey(rec.teamB || m.teamB)
              const setA = Number(rec.setA ?? 0)
              const setB = Number(rec.setB ?? 0)
              const scoreA = Number(rec.scoreA ?? 0)
              const scoreB = Number(rec.scoreB ?? 0)
              const winnerKey = normalizeTeamKey(resolveWinnerFromRecord(rec))

              if (stats.has(keyA)) {
                const sA = stats.get(keyA)
                sA.played += 1
                sA.setDiff += setA - setB
                sA.pointDiff += scoreA - scoreB
                if (winnerKey === keyA || setA > setB || (setA === setB && scoreA > scoreB)) {
                  sA.wins += 1
                }
              }
              if (stats.has(keyB)) {
                const sB = stats.get(keyB)
                sB.played += 1
                sB.setDiff += setB - setA
                sB.pointDiff += scoreB - scoreA
                if (winnerKey === keyB || setB > setA || (setA === setB && scoreB > scoreA)) {
                  sB.wins += 1
                }
              }
            })

            const ranked = Array.from(stats.values()).sort((x, y) => {
              if (y.wins !== x.wins) return y.wins - x.wins
              if (y.setDiff !== x.setDiff) return y.setDiff - x.setDiff
              if (y.pointDiff !== x.pointDiff) return y.pointDiff - x.pointDiff
              return x.teamName.localeCompare(y.teamName, 'zh-Hant')
            })

            map[poolId] = { poolId, poolName, rankedTeams: ranked }
          })
          return map
})

const resolveActualTeamNameForSlot = (slot) => {
          if (!slot) return ''
          const standing = poolStandingsById.value[slot.poolId]
          const rankIdx = Math.max(0, (Number(slot.rank) || 1) - 1)
          const rankedEntry = standing?.rankedTeams?.[rankIdx]
          if (rankedEntry && rankedEntry.played > 0) return rankedEntry.teamName
          return slot.label
}

const findEdgeScoreParts = (poolId, poolName, teamA, teamB) => {
          const cfg = currentConfig.value
          const matches = Array.isArray(cfg?.matches) ? cfg.matches : []
          const keyA = normalizeTeamKey(teamA)
          const keyB = normalizeTeamKey(teamB)

          const matched = matches.find(m =>
            (m.poolId === poolId || m.poolName === poolName) &&
            (
              (normalizeTeamKey(m.teamA) === keyA && normalizeTeamKey(m.teamB) === keyB) ||
              (normalizeTeamKey(m.teamA) === keyB && normalizeTeamKey(m.teamB) === keyA)
            )
          )

          const rec = findStageRecordForMatch(
            matched || { teamA, teamB, eventCategory: selectedCategory.value },
            'prelim'
          )
          if (!rec) return null

          const recAKey = normalizeTeamKey(rec.teamA)
          const recBKey = normalizeTeamKey(rec.teamB)
          const rawA = Number(rec.scoreA ?? 0)
          const rawB = Number(rec.scoreB ?? 0)

          let scoreA = rawA
          let scoreB = rawB

          if (keyA && keyB && recAKey && recBKey) {
            if (recAKey === keyA && recBKey === keyB) {
              scoreA = rawA
              scoreB = rawB
            } else if (recAKey === keyB && recBKey === keyA) {
              scoreA = rawB
              scoreB = rawA
            }
          }

          return { scoreA, scoreB }
}

const saveLocalConfigs = (configsMap) => {
          try {
            localStorage.setItem(STORAGE_DRAW_KEY, JSON.stringify(configsMap))
          } catch (err) {
            console.warn('寫入本機抽籤快取失敗:', err)
          }
}

const ensurePoolAdvanceDefaults = (count, existingMap = {}) => {
          const next = {}
          const n = Math.max(1, Number(count) || 1)
          for (let i = 1; i <= n; i++) {
            const pid = `pool_${i}`
            const defaultAdv = n === 1 ? 3 : 1
            next[pid] = Math.max(0, Number(existingMap[pid] ?? defaultAdv) || 0)
          }
          return next
}

watch(poolCount, (newVal) => {
          poolAdvanceMap.value = ensurePoolAdvanceDefaults(newVal, poolAdvanceMap.value)
})

const categories = computed(() => {
          const fromEntries = registeredEntries.value.map(e => (e.eventCategory || '').trim()).filter(Boolean)
          const fromRoster = Array.from(registrationProfileByName.value.values()).flatMap(p => Array.from(p.categories || []))
          const fromDb = Object.keys(drawConfigsByCategory.value || {})
          return Array.from(new Set([...DEFAULT_CATEGORIES, ...fromEntries, ...fromRoster, ...fromDb]))
})

const entriesInCategory = computed(() => registeredEntries.value.filter(e => e.eventCategory === selectedCategory.value))
const getEntryKey = (entry, idx = 0) => String(entry?.entryId ?? `${entry?.eventCategory || ''}__${entry?.displayTeamName || ''}__${idx}`)

const isEntryUnpaired = (entry) => {
          if (!entry || isSinglesCategory(entry.eventCategory)) return false
          if (entry.isPaired === false || entry.hasPartner === false || entry.unpaired === true) return true
          const cat = String(entry.eventCategory || '')
          if (!DOUBLES_CATEGORIES.includes(cat) && !cat.includes('雙打')) return false
          if (entry.partnerName || entry.partnerCode || entry.partnerEntryId) return false
          const teamName = String(entry.displayTeamName || '').trim()
          return !teamName || teamName.includes('待配對') || !/[/／+&、]/.test(teamName)
}

const getPairingStatusTone = (entry) => {
          if (isSinglesCategory(entry?.eventCategory)) return { code: 'singles', label: '單打已報名' }
          if (!isEntryUnpaired(entry)) return { code: 'paired', label: '已配對' }
          const hasCode = Boolean(String(entry?.pairingCode || entry?.partnerCode || '').trim())
          return hasCode ? { code: 'pending_code', label: '有配對碼·待配' } : { code: 'unpaired', label: '未配對' }
}

const modalEntriesInCategory = computed(() => registeredEntries.value.filter(e => e.eventCategory === modalActiveCategory.value))
const modalPairedEntries = computed(() => (isCurrentModalSingles.value ? [] : modalEntriesInCategory.value.filter(e => !isEntryUnpaired(e))))
const modalUnpairedEntries = computed(() => (isCurrentModalSingles.value ? [] : modalEntriesInCategory.value.filter(e => isEntryUnpaired(e))))

const resolveEntryGender = (entry) => {
          const direct = normalizeGender(entry?.gender)
          if (direct === '男' || direct === '女') return direct
          const cleanName = String(entry?.displayTeamName || '').replace(/（[^）]*）|\([^)]*\)/g, '').trim()
          return normalizeGender(registrationProfileByName.value.get(normalizePlayerNameKey(cleanName))?.gender)
}

const doublesRuleHint = computed(() => {
          const cat = String(modalActiveCategory.value || '')
          if (isSinglesCategory(cat)) return '單打組別無需進行雙打配對'
          if (cat.includes('男子雙打') || cat.includes('男雙')) return '男雙規則：僅可與男性待配對選手配對'
          if (cat.includes('女子雙打') || cat.includes('女雙')) return '女雙規則：僅可與女性待配對選手配對'
          if (cat.includes('混合雙打') || cat.includes('混雙')) return '混雙規則：需一男一女搭檔（未標示性別者可彈性顯示）'
          return '雙打配對：請選擇同組別待配對選手'
})

const getPartnerCandidatesFor = (srcEntry, srcKey) => {
          const cat = String(modalActiveCategory.value || '')
          const srcGender = resolveEntryGender(srcEntry)
          return modalUnpairedEntries.value.filter((cand, cIdx) => {
            const origIdx = modalUnpairedEntries.value.indexOf(cand)
            const candKey = getEntryKey(cand, origIdx >= 0 ? origIdx : cIdx)
            if (candKey === srcKey) return false
            const candGender = resolveEntryGender(cand)
            if (cat.includes('男子雙打') || cat.includes('男雙')) return !candGender || candGender === '男'
            if (cat.includes('女子雙打') || cat.includes('女雙')) return !candGender || candGender === '女'
            if (cat.includes('混合雙打') || cat.includes('混雙')) {
              if (srcGender === '男' && candGender === '男') return false
              if (srcGender === '女' && candGender === '女') return false
            }
            return true
          })
}

const extractPlayerNamesFromEntry = (item) => {
          const candidates = []
          if (Array.isArray(item?.players)) {
            item.players.forEach(p => candidates.push(typeof p === 'string' ? p : p?.name || ''))
          }
          if (item?.playerName) candidates.push(String(item.playerName))
          if (item?.partnerName) candidates.push(String(item.partnerName))
          if (item?.displayTeamName) {
            String(item.displayTeamName).replace(/（[^）]*）|\([^)]*\)/g, '').split(/[/／+&、,，]/).forEach(part => candidates.push(part))
          }
          return Array.from(new Set(candidates.map(n => String(n || '').trim()).filter(n => n && !n.includes('待配對') && !n.includes('配對碼'))))
}

const allPlayersSummary = computed(() => {
          const map = new Map()
          registrationProfileByName.value.forEach((profile, key) => {
            map.set(key, {
              key,
              registrationId: profile.id ?? null,
              name: profile.name,
              gender: profile.gender || '未標示',
              skillLevel: profile.skillLevel ?? '未標示',
              pairingCode: profile.pairingCode || '',
              registeredCategories: new Set(profile.categories || []),
              sampleEntryId: profile.id ?? key
            })
          })
          registeredEntries.value.forEach((item, idx) => {
            const names = extractPlayerNamesFromEntry(item)
            const entryGender = normalizeGender(item?.gender)
            const entryLevelNum = Number(item?.skillLevel)
            const hasValidEntryLevel = Number.isFinite(entryLevelNum) && entryLevelNum > 0
            names.forEach((rawName, pIdx) => {
              const key = normalizePlayerNameKey(rawName)
              if (!key) return
              if (!map.has(key)) {
                map.set(key, {
                  key,
                  registrationId: toPositiveIntOrNull(item?.registrationId),
                  name: rawName,
                  gender: entryGender || '未標示',
                  skillLevel: hasValidEntryLevel ? entryLevelNum : '未標示',
                  pairingCode: String(item?.pairingCode ?? item?.partnerCode ?? '').trim(),
                  registeredCategories: new Set(),
                  sampleEntryId: `${item.entryId ?? idx}_${pIdx}`
                })
              }
              if (item.eventCategory) map.get(key).registeredCategories.add(item.eventCategory)
            })
          })
          return Array.from(map.values()).map(p => ({ ...p, categoriesList: Array.from(p.registeredCategories) }))
})

const malePlayersCount = computed(() => allPlayersSummary.value.filter(p => normalizeGender(p.gender) === '男').length)
const femalePlayersCount = computed(() => allPlayersSummary.value.filter(p => normalizeGender(p.gender) === '女').length)

const filteredAllPlayersSummary = computed(() => {
          const kw = String(rosterSearchKeyword.value || '').trim().toLowerCase()
          const gFilter = rosterGenderFilter.value
          return allPlayersSummary.value.filter(p => {
            if ((gFilter === '男' || gFilter === '女') && normalizeGender(p.gender) !== gFilter) return false
            if (!kw) return true
            return String(p.name || '').toLowerCase().includes(kw) || p.categoriesList.some(c => c.toLowerCase().includes(kw))
          })
})

const unregisteredForModalCategory = computed(() =>
          allPlayersSummary.value.filter(p => !p.registeredCategories.has(modalActiveCategory.value))
)
const unpairedCountInSelectedCategory = computed(() =>
          isSinglesCategory(selectedCategory.value) ? 0 : entriesInCategory.value.filter(e => isEntryUnpaired(e)).length
)

const sanitizeSheetName = (rawName, fallback = 'Sheet') =>
          (String(rawName || fallback).replace(/[\\/?*[\]:]/g, '_').trim() || fallback).slice(0, 31)

const exportRegistrationsExcel = () => {
          const wb = XLSX.utils.book_new()
          const sortedPlayers = [...allPlayersSummary.value].sort((a, b) => {
            const gA = normalizeGender(a.gender) === '男' ? 0 : (normalizeGender(a.gender) === '女' ? 1 : 2)
            const gB = normalizeGender(b.gender) === '男' ? 0 : (normalizeGender(b.gender) === '女' ? 1 : 2)
            if (gA !== gB) return gA - gB
            return String(a.name || '').localeCompare(String(b.name || ''), 'zh-Hant')
          })
          const rows = sortedPlayers.map((pl, idx) => ({
            '編號': idx + 1,
            '選手姓名': pl.name,
            '性別': normalizeGender(pl.gender) || '未標示',
            '羽球級數': pl.skillLevel !== '未標示' ? pl.skillLevel : '',
            '報名組別數': pl.categoriesList.length,
            '參加組別': pl.categoriesList.join('、') || '尚無組別'
          }))
          const ws = XLSX.utils.json_to_sheet(rows)
          XLSX.utils.book_append_sheet(wb, ws, sanitizeSheetName('報名人員總表'))
          XLSX.writeFile(wb, `報名總名單_${new Date().toISOString().slice(0, 10).replace(/-/g, '')}.xlsx`)
}

const openRosterModal = (prefillCategory = null, initialTab = 'pair') => {
          const targetCat = prefillCategory || selectedCategory.value || '男子雙打'
          modalActiveCategory.value = targetCat
          modalActiveTab.value = isSinglesCategory(targetCat) && initialTab === 'pair' ? 'roster' : initialTab
          quickAddForm.value.targetCategories = [targetCat]
          modalFeedback.value = { type: '', text: '' }
          rosterModalOpen.value = true
}
const closeRosterModal = () => { rosterModalOpen.value = false }

const pickUnregisteredPlayer = (player) => {
          quickAddForm.value.selectedPlayerKey = player.key
          quickAddForm.value.name = player.name
          quickAddForm.value.gender = (player.gender === '男' || player.gender === '女') ? player.gender : '男'
          quickAddForm.value.skillLevel = Number.isFinite(Number(player.skillLevel)) && Number(player.skillLevel) > 0 ? Number(player.skillLevel) : 10
          if (!quickAddForm.value.targetCategories.includes(modalActiveCategory.value)) {
            quickAddForm.value.targetCategories = [modalActiveCategory.value]
          }
}

const submitQuickAddCategories = async () => {
          const cleanName = String(quickAddForm.value.name || '').trim()
          const cats = quickAddForm.value.targetCategories.filter(Boolean)
          if (!cleanName || cats.length === 0) {
            modalFeedback.value = { type: 'error', text: '請輸入選手姓名並至少勾選 1 個組別。' }
            return
          }
          isActionSubmitting.value = true
          modalFeedback.value = { type: '', text: '' }
          try {
            const res = await fetch(`${apiBaseUrl}/api/registrations`, {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({
                name: cleanName,
                gender: quickAddForm.value.gender,
                skillLevel: String(quickAddForm.value.skillLevel || 10),
                entries: cats.map(catName => ({ eventCategory: catName, partnerCodeInput: null }))
              })
            })
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            await refreshAllData()
            quickAddForm.value.selectedPlayerKey = ''
            quickAddForm.value.name = ''
            modalFeedback.value = { type: 'success', text: `已新增「${cleanName}」至 ${cats.join('、')}。` }
          } catch (err) {
            modalFeedback.value = { type: 'error', text: `新增失敗：${err.message}` }
          } finally {
            isActionSubmitting.value = false
          }
}

const pairWithSelectedPartner = async (srcEntry, srcIdx) => {
          const srcKey = getEntryKey(srcEntry, srcIdx)
          const chosenPartnerKey = quickPairTargets.value[srcKey] || ''
          const targetEntry = getPartnerCandidatesFor(srcEntry, srcKey).find((e, cIdx) => {
            const origIdx = modalUnpairedEntries.value.indexOf(e)
            return getEntryKey(e, origIdx >= 0 ? origIdx : cIdx) === chosenPartnerKey
          })
          if (!targetEntry) return
          isActionSubmitting.value = true
          modalFeedback.value = { type: '', text: '' }
          try {
            const cleanA = String(srcEntry.displayTeamName || '').trim()
            const cleanB = String(targetEntry.displayTeamName || '').trim()
            const res = await fetch(`${apiBaseUrl}/api/registrations/pair`, {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({
                eventCategory: modalActiveCategory.value,
                entryId: toPositiveIntOrNull(srcEntry.entryId),
                partnerEntryId: toPositiveIntOrNull(targetEntry.entryId),
                teamAName: cleanA,
                teamBName: cleanB,
                pairedDisplayTeamName: `${cleanA} / ${cleanB}`
              })
            })
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            quickPairTargets.value[srcKey] = ''
            await refreshAllData()
            modalFeedback.value = { type: 'success', text: `已完成配對：${cleanA} / ${cleanB}` }
          } catch (err) {
            modalFeedback.value = { type: 'error', text: `配對失敗：${err.message}` }
          } finally {
            isActionSubmitting.value = false
          }
}

const unpairTeamEntry = async (entry) => {
          isActionSubmitting.value = true
          modalFeedback.value = { type: '', text: '' }
          try {
            const res = await fetch(`${apiBaseUrl}/api/registrations/unpair`, {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({ entryId: toPositiveIntOrNull(entry?.entryId), eventCategory: entry?.eventCategory })
            })
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            await refreshAllData()
            modalFeedback.value = { type: 'success', text: `已解除「${entry.displayTeamName}」配對，兩人已回到待配對區。` }
          } catch (err) {
            modalFeedback.value = { type: 'error', text: `解除配對失敗：${err.message}` }
          } finally {
            isActionSubmitting.value = false
          }
}

const deleteTeamOrEntry = async (entry) => {
          const entryId = toPositiveIntOrNull(entry?.entryId)
          if (!entryId) return
          if (!confirm(`確定要移除「${entry.displayTeamName}」的此組別報名嗎？`)) return
          isActionSubmitting.value = true
          modalFeedback.value = { type: '', text: '' }
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/registrations/${entryId}`, { method: 'DELETE' })
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            await refreshAllData()
            modalFeedback.value = { type: 'success', text: '已移除報名紀錄' }
          } catch (err) {
            modalFeedback.value = { type: 'error', text: `移除失敗：${err.message}` }
          } finally {
            isActionSubmitting.value = false
          }
}

const deletePlayerFromRoster = async (player) => {
          const regId = toPositiveIntOrNull(player?.registrationId)
          if (!regId) return
          if (!confirm(`確定要從報名總表刪除「${player.name}」嗎？`)) return
          isActionSubmitting.value = true
          modalFeedback.value = { type: '', text: '' }
          try {
            const res = await fetch(`${apiBaseUrl}/api/registrations/${regId}`, { method: 'DELETE' })
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            await refreshAllData()
            modalFeedback.value = { type: 'success', text: `已刪除選手「${player.name}」` }
          } catch (err) {
            modalFeedback.value = { type: 'error', text: `刪除失敗：${err.message}` }
          } finally {
            isActionSubmitting.value = false
          }
}

const previewPools = computed(() => {
          const count = Math.max(1, Math.min(Number(poolCount.value) || 1, Math.max(1, entriesInCategory.value.length)))
          const cfgPools = currentConfig.value?.pools
          if (Array.isArray(cfgPools) && cfgPools.length === count) {
            return cfgPools.map((p, idx) => ({
              poolId: p.poolId || `pool_${idx + 1}`,
              poolName: p.poolName || getPoolLabel(idx),
              teamCount: Array.isArray(p.teams) ? p.teams.length : 0
            }))
          }
          const totalTeams = entriesInCategory.value.length
          return Array.from({ length: count }, (_, idx) => ({
            poolId: `pool_${idx + 1}`,
            poolName: getPoolLabel(idx),
            teamCount: totalTeams > 0 ? Math.floor(totalTeams / count) + (idx < (totalTeams % count) ? 1 : 0) : 0
          }))
})

const shuffleArray = (list) => {
          const arr = [...list]
          for (let i = arr.length - 1; i > 0; i--) {
            const j = Math.floor(Math.random() * (i + 1))
            ;[arr[i], arr[j]] = [arr[j], arr[i]]
          }
          return arr
}

const qualifierSlotOptions = computed(() => {
          const activeAdvanceMap = currentConfig.value?.playoffConfig?.poolAdvanceMap || poolAdvanceMap.value || {}
          const rawPools = Array.isArray(currentConfig.value?.pools) && currentConfig.value.pools.length > 0
            ? currentConfig.value.pools
            : previewPools.value
          const maxRank = Math.max(1, ...rawPools.map(p => Math.max(0, Number(activeAdvanceMap[p.poolId] ?? 1) || 0)))
          const list = []
          for (let rank = 1; rank <= maxRank; rank++) {
            rawPools.forEach((p, idx) => {
              const pid = p.poolId || `pool_${idx + 1}`
              const pname = p.poolName || getPoolLabel(idx)
              const limit = Math.max(0, Number(activeAdvanceMap[pid] ?? 1) || 0)
              if (rank <= limit) {
                list.push({ key: `${pid}_rank_${rank}`, label: `${pname}第${rank}名`, poolId: pid, poolName: pname, rank })
              }
            })
          }
          return list
})

const totalAdvancingFromPools = computed(() => qualifierSlotOptions.value.length)
const maxSelectableSeeds = computed(() => Math.max(0, totalAdvancingFromPools.value - 2))

const buildStaggeredRankOrder = (optionsList) => {
          if (!Array.isArray(optionsList) || optionsList.length <= 1) return [...(optionsList || [])]
          const byRank = new Map()
          for (const item of optionsList) {
            const r = Number(item.rank) || 1
            if (!byRank.has(r)) byRank.set(r, [])
            byRank.get(r).push(item)
          }
          const ranks = Array.from(byRank.keys()).sort((a, b) => a - b)
          const queue1 = [...(byRank.get(1) || [])]
          const raw2 = [...(byRank.get(2) || [])]
          const queue2 = raw2.length === 2 ? [raw2[1], raw2[0]] : raw2
          const other = ranks.filter(r => r > 2).flatMap(r => byRank.get(r) || [])
          const result = []
          let turn = queue1.length >= queue2.length ? 1 : 2
          while (queue1.length > 0 || queue2.length > 0) {
            const prev = result[result.length - 1] || null
            const pick = (q) => {
              if (!prev) return q.shift()
              const idx = q.findIndex(c => c.poolId !== prev.poolId)
              return idx >= 0 ? q.splice(idx, 1)[0] : q.shift()
            }
            if (turn === 1 && queue1.length > 0) {
              result.push(pick(queue1))
              turn = queue2.length > 0 ? 2 : 1
            } else if (turn === 2 && queue2.length > 0) {
              result.push(pick(queue2))
              turn = queue1.length > 0 ? 1 : 2
            } else {
              result.push(pick(queue1.length > 0 ? queue1 : queue2))
            }
          }
          return [...result, ...other]
}

const buildCrossPoolRankPairs = (optionsList, pairingRule = 'A1_B2_C1_D2') => {
          const list = Array.isArray(optionsList) ? [...optionsList] : []
          const byPoolRank = new Map()

          for (const item of list) {
            const pool = String(item.poolName || item.poolId || '').replace(/\s*組$/, '').trim().toUpperCase()
            const rank = Number(item.rank || 0)
            if (!byPoolRank.has(pool)) byPoolRank.set(pool, {})
            byPoolRank.get(pool)[rank] = item
          }

          const pools = Array.from(byPoolRank.keys()).sort()
          const rank1List = pools.map(p => byPoolRank.get(p)?.[1]).filter(Boolean)
          const rank2List = pools.map(p => byPoolRank.get(p)?.[2]).filter(Boolean)
          const others = list.filter(o => Number(o.rank) !== 1 && Number(o.rank) !== 2)

          if (pools.length === 4 && rank1List.length === 4 && rank2List.length === 4 && others.length === 0) {
            const [A1, B1, C1, D1] = rank1List
            const [A2, B2, C2, D2] = rank2List
            if (pairingRule === 'A1_D2_C1_B2') {
              return [A1, D2, C1, B2, B1, C2, D1, A2]
            }
            return [A1, B2, C1, D2, B1, A2, D1, C2]
          }

          if (pools.length >= 2 && rank1List.length === pools.length && rank2List.length === pools.length && others.length === 0) {
            const n = pools.length
            const ordered = []
            for (let i = 0; i < n; i++) {
              ordered.push(rank1List[i], rank2List[(i + 1) % n])
            }
            return ordered
          }

          return buildStaggeredRankOrder(list)
}

const resolveSeedAndChallengerSlots = (optionsList, seedCountVal, savedSeedKeys = [], savedChallengerOrderKeys = [], mode = playoffPlacementMode.value) => {
          const safeMaxSeeds = Math.max(0, optionsList.length - 2)
          const safeSeedCount = Math.max(0, Math.min(safeMaxSeeds, Number(seedCountVal) || 0))
          const allKeys = optionsList.map(o => o.key)
          const optionByKey = new Map(optionsList.map(o => [o.key, o]))

          let chosenSeedKeys = []
          if (safeSeedCount > 0) {
            if (mode === 'random_draw') {
              const validSaved = savedSeedKeys.filter(k => optionByKey.has(k))
              if (validSaved.length >= safeSeedCount) {
                chosenSeedKeys = validSaved.slice(0, safeSeedCount)
              } else {
                const rem = shuffleArray(allKeys.filter(k => !validSaved.includes(k)))
                chosenSeedKeys = [...validSaved, ...rem.slice(0, safeSeedCount - validSaved.length)]
              }
            } else {
              chosenSeedKeys = buildStaggeredRankOrder(optionsList).slice(0, safeSeedCount).map(o => o.key)
            }
          }

          const seedSet = new Set(chosenSeedKeys)
          const seedSlots = chosenSeedKeys.map((k, idx) => ({
            ...optionByKey.get(k),
            isSeed: true,
            seedNumber: idx + 1,
            branchIndex: idx + 1,
            branchName: `★ 種子 ${idx + 1}`
          }))

          const remainingOptions = optionsList.filter(o => !seedSet.has(o.key))
          let orderedChallengers = []
          if (mode === 'random_draw') {
            const remByKey = new Map(remainingOptions.map(o => [o.key, o]))
            for (const k of savedChallengerOrderKeys) {
              if (remByKey.has(k)) {
                orderedChallengers.push(remByKey.get(k))
                remByKey.delete(k)
              }
            }
            if (remByKey.size > 0) orderedChallengers.push(...shuffleArray(Array.from(remByKey.values())))
          } else {
            orderedChallengers = buildStaggeredRankOrder(remainingOptions)
          }

          const challengerSlots = orderedChallengers.map((item) => ({
            ...item,
            isSeed: false,
            seedNumber: null,
            branchIndex: seedSlots.length + 1,
            branchName: '晉級籤位'
          }))

          return {
            chosenSeedKeys,
            orderedChallengerKeys: challengerSlots.map(c => c.key),
            seedSlots,
            challengerSlots,
            branchCount: Math.max(1, seedSlots.length + (challengerSlots.length > 0 ? 1 : 0))
          }
}

const buildPlayoffConfigPayload = (seedKeysVal = drawnSeedKeys.value, challengerKeysVal = drawnSlotOrderKeys.value) => {
          const seeds = Math.max(0, Math.min(maxSelectableSeeds.value, Number(playoffSeedCount.value) || 0))
          const resolved = resolveSeedAndChallengerSlots(qualifierSlotOptions.value, seeds, seedKeysVal, challengerKeysVal, playoffPlacementMode.value)
          return {
            branchCount: resolved.branchCount,
            seedCount: seeds,
            drawnSeedKeys: resolved.chosenSeedKeys,
            placementMode: playoffPlacementMode.value,
            drawnSlotOrderKeys: resolved.orderedChallengerKeys,
            poolAdvanceMap: { ...poolAdvanceMap.value }
          }
}

const syncFormWithCategory = (cat) => {
          const cfg = drawConfigsByCategory.value[cat]
          if (cfg) {
            const pCount = cfg.poolCount || 1
            poolCount.value = pCount
            roundMode.value = cfg.roundMode || 'single'
            roundLabel.value = cfg.roundLabel || '預賽 / 小組賽'
            poolAdvanceMap.value = ensurePoolAdvanceDefaults(pCount, cfg.playoffConfig?.poolAdvanceMap || {})
            playoffSeedCount.value = Math.max(0, Number(cfg.playoffConfig?.seedCount ?? 0) || 0)
            playoffPlacementMode.value = cfg.playoffConfig?.placementMode || 'random_draw'
            drawnSeedKeys.value = Array.isArray(cfg.playoffConfig?.drawnSeedKeys) ? [...cfg.playoffConfig.drawnSeedKeys] : []
            drawnSlotOrderKeys.value = Array.isArray(cfg.playoffConfig?.drawnSlotOrderKeys) ? [...cfg.playoffConfig.drawnSlotOrderKeys] : []
          } else {
            poolAdvanceMap.value = ensurePoolAdvanceDefaults(poolCount.value, poolAdvanceMap.value)
            drawnSeedKeys.value = []
            drawnSlotOrderKeys.value = []
          }
}

const setAllPoolsAdvanceTo = (n) => {
          const safe = Math.max(0, Number(n) || 0)
          const next = {}
          for (const p of previewPools.value) next[p.poolId] = safe
          poolAdvanceMap.value = { ...poolAdvanceMap.value, ...next }
}

const buildPolygonCycleGeometry = (teamNames, poolId = '', poolName = '') => {
          const n = teamNames.length
          const cx = 220
          const cy = 160
          const r = n >= 4 ? 82 : 68
          if (n <= 0) return { nodes: [], edges: [], cx, cy }

          const getColor = (idx) => PLAYER_COLORS[idx % PLAYER_COLORS.length]

          if (n === 2) {
            const p1 = { x: cx - 84, y: cy }
            const p2 = { x: cx + 84, y: cy }
            const parts = findEdgeScoreParts(poolId, poolName, teamNames[0], teamNames[1])
            const isUnplayed = !parts
            return {
              cx,
              cy,
              nodes: [
                { index: 0, name: teamNames[0], color: getColor(0), x: p1.x, y: p1.y, labelX: p1.x, labelY: p1.y - 28, anchor: 'middle' },
                { index: 1, name: teamNames[1], color: getColor(1), x: p2.x, y: p2.y, labelX: p2.x, labelY: p2.y + 34, anchor: 'middle' }
              ],
              edges: [{
                from: 0, to: 1,
                x1: p1.x, y1: p1.y, x2: p2.x, y2: p2.y,
                colorA: getColor(0), colorB: getColor(1),
                isUnplayed,
                scoreA: isUnplayed ? null : parts.scoreA,
                scoreB: isUnplayed ? null : parts.scoreB,
                scoreText: isUnplayed ? '' : `${parts.scoreA}:${parts.scoreB}`,
                midX: cx, midY: cy - 22,
                isDiagonal: false
              }]
            }
          }

          const nodes = teamNames.map((name, idx) => {
            const angle = -Math.PI / 2 + (2 * Math.PI * idx) / n
            const x = cx + r * Math.cos(angle)
            const y = cy + r * Math.sin(angle)
            const cosA = Math.cos(angle)
            const sinA = Math.sin(angle)
            return {
              index: idx,
              name,
              color: getColor(idx),
              x, y,
              labelX: cosA > 0.25 ? x + 26 : (cosA < -0.25 ? x - 26 : x),
              labelY: sinA < -0.7 ? y - 26 : (sinA > 0.7 ? y + 34 : y + 4),
              anchor: cosA > 0.25 ? 'start' : (cosA < -0.25 ? 'end' : 'middle')
            }
          })

          const edges = []
          let diagIdx = 0

          for (let i = 0; i < n; i++) {
            for (let j = i + 1; j < n; j++) {
              const pA = nodes[i]
              const pB = nodes[j]
              const parts = findEdgeScoreParts(poolId, poolName, teamNames[i], teamNames[j])
              const isUnplayed = !parts

              const isAdjacent = (j === i + 1) || (i === 0 && j === n - 1)
              const isDiagonal = n >= 4 && !isAdjacent

              const dx = pB.x - pA.x
              const dy = pB.y - pA.y
              const len = Math.hypot(dx, dy) || 1
              const nx = -dy / len
              const ny = dx / len

              let sx = (pA.x + pB.x) / 2
              let sy = (pA.y + pB.y) / 2

              if (isDiagonal) {
                if (n === 4) {
                  if (i === 0 && j === 2) {
                    sx = cx
                    sy = cy - 22
                  } else if (i === 1 && j === 3) {
                    sx = cx
                    sy = cy + 22
                  } else {
                    const t = diagIdx % 2 === 0 ? 0.3 : 0.7
                    sx = pA.x + dx * t + nx * 16
                    sy = pA.y + dy * t + ny * 16
                  }
                } else {
                  const t = diagIdx % 2 === 0 ? 0.3 : 0.7
                  const side = diagIdx % 2 === 0 ? -1 : 1
                  sx = pA.x + dx * t + nx * side * 16
                  sy = pA.y + dy * t + ny * side * 16
                }
                diagIdx++
              } else {
                const outSign = ((sx - cx) * nx + (sy - cy) * ny) >= 0 ? 1 : -1
                const isVerticalSide = Math.abs(nx) > 0.85
                const push = n === 3 ? 24 : (isVerticalSide ? 46 : 24)
                sx += nx * outSign * push
                sy += ny * outSign * push
              }

              edges.push({
                from: i, to: j,
                x1: pA.x, y1: pA.y, x2: pB.x, y2: pB.y,
                colorA: pA.color, colorB: pB.color,
                isUnplayed,
                scoreA: isUnplayed ? null : parts.scoreA,
                scoreB: isUnplayed ? null : parts.scoreB,
                scoreText: isUnplayed ? '' : `${parts.scoreA}:${parts.scoreB}`,
                midX: sx, midY: sy,
                isDiagonal
              })
            }
          }

          return { cx, cy, nodes, edges }
}

const prelimDiagramPools = computed(() => {
          const cfg = currentConfig.value
          if (!cfg || !Array.isArray(cfg.pools)) return []
          const allMatches = Array.isArray(cfg.matches) ? cfg.matches : []
          return cfg.pools.map((pool, idx) => {
            const poolId = pool.poolId || `pool_${idx + 1}`
            const poolName = pool.poolName || getPoolLabel(idx)
            const teamNames = (Array.isArray(pool.teams) ? pool.teams : []).map(t => t.displayTeamName)
            return {
              poolId,
              poolName,
              shortCode: getPoolShortCode(poolName, idx),
              advanceCount: cfg.playoffConfig?.poolAdvanceMap?.[poolId] ?? poolAdvanceMap.value[poolId] ?? 1,
              teamNames,
              poolMatches: allMatches.filter(m => m.poolId === poolId || m.poolName === poolName),
              geometry: buildPolygonCycleGeometry(teamNames, poolId, poolName)
            }
          })
})

const buildPlayoffBracketAndMatches = (
          category,
          optionsList,
          seedCountVal,
          savedSeedKeys = [],
          savedChallengerKeys = [],
          mode = playoffPlacementMode.value,
          existingPlayoffMatches = []
) => {
          const resolved = resolveSeedAndChallengerSlots(optionsList, seedCountVal, savedSeedKeys, savedChallengerKeys, mode)
          const matches = []
          let playoffNo = 1
          const stamp = Date.now()
          const orderedLeafSlots = mode === 'by_rank'
            ? buildCrossPoolRankPairs(optionsList)
            : [...resolved.seedSlots, ...resolved.challengerSlots]

          const slotRowHeight = 72
          const slotBoxWidth = 186
          const slotBoxHeight = 48
          const matchBoxWidth = 228
          const matchBoxHeight = 78

          const placedSlots = orderedLeafSlots.map((item, idx) => {
            const isSeedItem = resolved.seedSlots.some(s => s.key === item.key)
            const actualName = resolveActualTeamNameForSlot(item)
            return {
              id: `leaf_${item.key}_${idx}`,
              key: item.key,
              poolId: item.poolId,
              rank: item.rank,
              rawLabel: item.label,
              label: actualName && actualName !== item.label ? `${actualName}（${item.label}）` : item.label,
              actualTeamName: actualName || item.label,
              branchName: isSeedItem ? `★ 種子 ${idx + 1}` : '晉級籤位',
              branchIndex: idx + 1,
              isSeed: isSeedItem,
              isWinnerSlot: false,
              x: 16,
              y: 24 + idx * slotRowHeight + slotBoxHeight / 2,
              width: slotBoxWidth,
              height: slotBoxHeight
            }
          })

          const slotByKey = new Map(placedSlots.map(s => [s.key, s]))
          const matchCards = []
          const connectors = []
          let activeNodes = placedSlots.map(n => ({ ...n }))
          let roundIdx = 1
          let colIndex = 1

          while (activeNodes.length >= 2) {
            const nextRoundNodes = []
            const isFinalRound = activeNodes.length === 2
            const colX = 16 + slotBoxWidth + (colIndex - 1) * 276 + 48

            for (let i = 0; i + 1 < activeNodes.length; i += 2) {
              const matchNumber = playoffNo++
              const playoffCode = `複賽${matchNumber}`
              const nodeA = activeNodes[i]
              const nodeB = activeNodes[i + 1]
              const stageDesc = isFinalRound ? '冠軍決賽' : (activeNodes.length === 4 ? '準決賽' : `第${roundIdx}輪`)
              const matchedRow = Array.isArray(existingPlayoffMatches)
                ? existingPlayoffMatches.find(r => Number(r.playoffNumber) === Number(matchNumber))
                : null

              const hasManualTeams = matchedRow &&
                !isPlaceholderParticipant(matchedRow.teamA) &&
                !isPlaceholderParticipant(matchedRow.teamB)

              const teamAName = hasManualTeams ? matchedRow.teamA : (nodeA.actualTeamName || nodeA.label || '待定')
              const teamBName = hasManualTeams ? matchedRow.teamB : (nodeB.actualTeamName || nodeB.label || '待定')

              const rec = findStageRecordForMatch(
                { teamA: teamAName, teamB: teamBName, eventCategory: category, playoffNumber: matchNumber },
                'playoff'
              )

              const displayTeamA = teamAName
              const displayTeamB = teamBName
              const scoreInfo = rec ? buildOrientedScoreInfo(rec, displayTeamA, displayTeamB) : null
              const recWinner = scoreInfo?.winner || ''
              const winnerSide = scoreInfo?.winnerSide || ''

              if (winnerSide === 'A' && nodeA.key && slotByKey.has(nodeA.key)) {
                slotByKey.get(nodeA.key).isWinnerSlot = true
              } else if (winnerSide === 'B' && nodeB.key && slotByKey.has(nodeB.key)) {
                slotByKey.get(nodeB.key).isWinnerSlot = true
              }

              matches.push({
                drawMatchId: matchedRow?.drawMatchId || `${category}_po_${stamp}_${matchNumber}`,
                playoffNumber: matchNumber,
                poolId: 'playoff',
                poolName: playoffCode,
                eventCategory: category,
                stageType: 'playoff',
                playoffRoundNumber: roundIdx,
                stageCode: 'PLAYOFF',
                roundCode: roundIdx,
                bracketCode: isFinalRound ? 'FINAL' : `ROUND_${roundIdx}`,
                round: playoffCode,
                slotAKey: nodeA.key || '',
                slotBKey: nodeB.key || '',
                slotALabel: nodeA.rawLabel || nodeA.label,
                slotBLabel: nodeB.rawLabel || nodeB.label,
                teamA: displayTeamA,
                teamB: displayTeamB,
                teamAEntryId: null,
                teamBEntryId: null,
                winner: recWinner || ''
              })

              const centerY = (nodeA.y + nodeB.y) / 2
              matchCards.push({
                id: `m_${matchNumber}`,
                matchNumber,
                label: playoffCode,
                teamA: displayTeamA,
                teamB: displayTeamB,
                winnerSide,
                matchupText: `${displayTeamA} vs ${displayTeamB}`,
                subLabel: recWinner
                  ? `分數 ${scoreInfo.compactScoreText} · 勝:${recWinner}`
                  : stageDesc,
                scoreLabel: scoreInfo ? scoreInfo.compactScoreText : '',
                winnerLabel: recWinner || '',
                isFinal: isFinalRound,
                x: colX,
                y: centerY,
                width: matchBoxWidth,
                height: matchBoxHeight
              })
              connectors.push({
                id: `conn_${matchNumber}`,
                type: 'bracket_pair',
                winnerSide,
                fromTop: { x: nodeA.x + nodeA.width, y: nodeA.y },
                fromBottom: { x: nodeB.x + nodeB.width, y: nodeB.y },
                toBox: { x: colX, y: centerY }
              })

              const winnerName = recWinner || `${playoffCode}勝方`
              nextRoundNodes.push({
                id: `win_${matchNumber}`,
                label: winnerName,
                actualTeamName: winnerName,
                branchIndex: nodeA.branchIndex,
                isSeed: false,
                x: colX,
                y: centerY,
                width: matchBoxWidth,
                height: matchBoxHeight
              })
            }
            if (activeNodes.length % 2 === 1) nextRoundNodes.push(activeNodes[activeNodes.length - 1])
            activeNodes = nextRoundNodes
            roundIdx++
            colIndex++
          }

          const finalCard = matchCards[matchCards.length - 1] || null
          const crownX = finalCard ? finalCard.x + finalCard.width + 44 : 16 + slotBoxWidth + 60
          const crownY = finalCard ? finalCard.y : 96
          if (finalCard) {
            connectors.push({
              id: 'conn_crown',
              type: 'crown_line',
              hasWinner: Boolean(finalCard.winnerLabel),
              fromX: finalCard.x + finalCard.width,
              fromY: finalCard.y,
              toX: crownX,
              toY: crownY
            })
          }

          return {
            matches,
            tree: {
              branchCount: resolved.branchCount,
              seedSummary: resolved.seedSlots.length > 0 ? resolved.seedSlots.map(s => `${s.label}（種子）`).join('、') : '無',
              placementModeLabel: mode === 'random_draw' ? '抽籤決定種子與位置' : '各組第1名錯開 · 對別組第2名',
              slotCount: placedSlots.length,
              svgWidth: Math.max(760, crownX + 146),
              svgHeight: Math.max(180, 48 + Math.max(1, placedSlots.length) * slotRowHeight),
              placedSlots,
              matchCards,
              connectors,
              crownBox: {
                x: crownX,
                y: crownY - 34,
                width: 118,
                height: 68,
                championName: finalCard?.winnerLabel || '冠軍',
                hasChampion: Boolean(finalCard?.winnerLabel)
              }
            }
          }
}

const buildPairBracketPath = (conn) => {
          const spineX = Math.min(conn.toBox.x - 14, Math.max(conn.fromTop.x, conn.fromBottom.x) + 22)
          return `M ${conn.fromTop.x} ${conn.fromTop.y} L ${spineX} ${conn.fromTop.y} L ${spineX} ${conn.fromBottom.y} L ${conn.fromBottom.x} ${conn.fromBottom.y} M ${spineX} ${conn.toBox.y} L ${conn.toBox.x} ${conn.toBox.y}`
}

const playoffTournamentTree = computed(() => {
          const cfg = currentConfig.value
          const seedCount = Math.max(0, Number(cfg?.playoffConfig?.seedCount ?? playoffSeedCount.value) || 0)
          const activeMode = cfg?.playoffConfig?.placementMode || playoffPlacementMode.value
          const activeSeedKeys = cfg?.playoffConfig?.drawnSeedKeys || drawnSeedKeys.value
          const activeChallengerKeys = cfg?.playoffConfig?.drawnSlotOrderKeys || drawnSlotOrderKeys.value
          return buildPlayoffBracketAndMatches(
            selectedCategory.value,
            qualifierSlotOptions.value,
            seedCount,
            activeSeedKeys,
            activeChallengerKeys,
            activeMode,
            cfg?.playoffMatches || []
          ).tree
})

// ==================== 產出初賽 / 複賽結果圖 ====================
const triggerCanvasDownload = (canvas, fileName) => {
          const url = canvas.toDataURL('image/png')
          const a = document.createElement('a')
          a.href = url
          a.download = fileName
          document.body.appendChild(a)
          a.click()
          document.body.removeChild(a)
}

const drawRoundRectCanvas = (ctx, x, y, w, h, r) => {
          const radius = Math.min(r, w / 2, h / 2)
          ctx.beginPath()
          ctx.moveTo(x + radius, y)
          ctx.arcTo(x + w, y, x + w, y + h, radius)
          ctx.arcTo(x + w, y + h, x, y + h, radius)
          ctx.arcTo(x, y + h, x, y, radius)
          ctx.arcTo(x, y, x + w, y, radius)
          ctx.closePath()
}

const exportPrelimResultImage = () => {
          const pools = prelimDiagramPools.value || []
          if (pools.length === 0) {
            alert('目前尚無預賽循環幾何圖可產出。')
            return
          }

          isExportingImage.value = true
          try {
            const scale = 2
            const cols = pools.length === 1 ? 1 : 2
            const rows = Math.ceil(pools.length / cols)
            const cardW = 460
            const headerH = 92
            const svgBoxH = 320
            const rowH = 26
            const cardHeights = pools.map((dp) => {
              const standingsCount = poolStandingsById.value[dp.poolId]?.rankedTeams?.length || 0
              return 38 + svgBoxH + 12 + standingsCount * rowH + 16
            })
            const rowHeights = Array.from({ length: rows }, (_, rIdx) =>
              Math.max(...cardHeights.slice(rIdx * cols, rIdx * cols + cols))
            )

            const padX = 24
            const gap = 18
            const width = padX * 2 + cols * cardW + (cols - 1) * gap
            const height = headerH + rowHeights.reduce((a, b) => a + b, 0) + (rows - 1) * gap + 24

            const canvas = document.createElement('canvas')
            canvas.width = width * scale
            canvas.height = height * scale
            const ctx = canvas.getContext('2d')
            ctx.scale(scale, scale)

            ctx.fillStyle = '#f8fafc'
            ctx.fillRect(0, 0, width, height)

            ctx.fillStyle = '#0f172a'
            ctx.font = 'bold 22px system-ui, -apple-system, "Microsoft JhengHei", sans-serif'
            ctx.fillText(`${selectedCategory.value} · 預賽循環結果圖`, padX, 40)

            ctx.fillStyle = '#64748b'
            ctx.font = '13px system-ui, -apple-system, "Microsoft JhengHei", sans-serif'
            ctx.fillText(`共 ${pools.length} 組 · 產出時間：${new Date().toLocaleString('zh-TW', { hour12: false })}`, padX, 66)

            let currentY = headerH
            pools.forEach((dp, idx) => {
              const rIdx = Math.floor(idx / cols)
              const cIdx = idx % cols
              const x = padX + cIdx * (cardW + gap)
              const y = currentY + (rIdx > 0 ? rowHeights.slice(0, rIdx).reduce((a, b) => a + b, 0) + rIdx * gap : 0)
              const cardH = rowHeights[rIdx]

              ctx.fillStyle = '#ffffff'
              ctx.strokeStyle = '#cbd5e1'
              ctx.lineWidth = 1.2
              drawRoundRectCanvas(ctx, x, y, cardW, cardH, 12)
              ctx.fill()
              ctx.stroke()

              ctx.fillStyle = '#0f172a'
              ctx.font = 'bold 15px system-ui, -apple-system, "Microsoft JhengHei", sans-serif'
              ctx.textAlign = 'left'
              ctx.fillText(dp.poolName, x + 14, y + 26)

              ctx.fillStyle = '#475569'
              ctx.font = '13px system-ui, -apple-system, "Microsoft JhengHei", sans-serif'
              ctx.textAlign = 'right'
              ctx.fillText(`取 ${dp.advanceCount} 名晉級`, x + cardW - 14, y + 26)

              const geom = dp.geometry
              const ox = x + 10
              const oy = y + 38

              ctx.fillStyle = '#f8fafc'
              drawRoundRectCanvas(ctx, ox, oy, cardW - 20, svgBoxH, 8)
              ctx.fill()

              const scaleX = (cardW - 20) / 440
              const scaleY = svgBoxH / 320

              ;(geom.edges || []).forEach((edge) => {
                const x1 = ox + edge.x1 * scaleX
                const y1 = oy + edge.y1 * scaleY
                const x2 = ox + edge.x2 * scaleX
                const y2 = oy + edge.y2 * scaleY
                const grad = ctx.createLinearGradient(x1, y1, x2, y2)
                grad.addColorStop(0, edge.colorA)
                grad.addColorStop(1, edge.colorB)

                ctx.save()
                ctx.strokeStyle = grad
                ctx.lineWidth = 2.2
                if (edge.isDiagonal) ctx.setLineDash([4, 3])
                ctx.beginPath()
                ctx.moveTo(x1, y1)
                ctx.lineTo(x2, y2)
                ctx.stroke()
                ctx.restore()
              })

              ;(geom.edges || []).forEach((edge) => {
                const mx = ox + edge.midX * scaleX
                const my = oy + edge.midY * scaleY
                ctx.fillStyle = '#ffffff'
                ctx.strokeStyle = '#94a3b8'
                ctx.lineWidth = 1.2
                drawRoundRectCanvas(ctx, mx - 27, my - 11, 54, 22, 6)
                ctx.fill()
                ctx.stroke()

                ctx.font = 'bold 11px system-ui, sans-serif'
                ctx.textAlign = 'center'
                ctx.textBaseline = 'middle'
                const aTxt = String(edge.scoreA ?? '')
                const bTxt = String(edge.scoreB ?? '')
                ctx.fillStyle = edge.colorA
                ctx.fillText(aTxt, mx - 13, my + 0.5)
                ctx.fillStyle = '#475569'
                ctx.fillText(':', mx, my + 0.5)
                ctx.fillStyle = edge.colorB
                ctx.fillText(bTxt, mx + 13, my + 0.5)
              })

              ;(geom.nodes || []).forEach((node) => {
                const nx = ox + node.x * scaleX
                const ny = oy + node.y * scaleY
                ctx.beginPath()
                ctx.arc(nx, ny, 14, 0, Math.PI * 2)
                ctx.fillStyle = node.color
                ctx.fill()

                ctx.fillStyle = '#ffffff'
                ctx.font = 'bold 11px system-ui, sans-serif'
                ctx.textAlign = 'center'
                ctx.textBaseline = 'middle'
                ctx.fillText(String(node.index + 1), nx, ny + 0.5)

                ctx.fillStyle = node.color
                ctx.font = 'bold 12px system-ui, -apple-system, "Microsoft JhengHei", sans-serif'
                ctx.textAlign = node.anchor === 'start' ? 'left' : (node.anchor === 'end' ? 'right' : 'center')
                ctx.fillText(node.name, ox + node.labelX * scaleX, oy + node.labelY * scaleY)
              })

              const ranked = poolStandingsById.value[dp.poolId]?.rankedTeams || []
              let sy = oy + svgBoxH + 14
              ranked.forEach((row, rRankIdx) => {
                ctx.fillStyle = '#f1f5f9'
                drawRoundRectCanvas(ctx, ox, sy, cardW - 20, 22, 6)
                ctx.fill()

                ctx.fillStyle = '#0f172a'
                ctx.font = '600 12px system-ui, -apple-system, "Microsoft JhengHei", sans-serif'
                ctx.textAlign = 'left'
                ctx.textBaseline = 'middle'
                ctx.fillText(`#${rRankIdx + 1} ${row.teamName}`, ox + 10, sy + 11)

                ctx.fillStyle = '#334155'
                ctx.textAlign = 'right'
                ctx.fillText(`${row.wins}勝 · 局差${row.setDiff} · 分差${row.pointDiff}`, ox + cardW - 30, sy + 11)
                sy += rowH
              })
            })

            const dateTag = new Date().toISOString().slice(0, 10).replace(/-/g, '')
            triggerCanvasDownload(canvas, `初賽結果圖_${selectedCategory.value}_${dateTag}.png`)
            statusMessage.value = `🖼️ 已產出「${selectedCategory.value}」初賽循環結果圖。`
          } catch (err) {
            console.error('產出初賽結果圖失敗:', err)
            alert(`產出初賽結果圖失敗：${err.message}`)
          } finally {
            isExportingImage.value = false
          }
}

const exportPlayoffResultImage = () => {
          const tree = playoffTournamentTree.value
          if (!tree || !Array.isArray(tree.matchCards) || tree.matchCards.length === 0) {
            alert('目前尚無複賽淘汰籤表可產出。')
            return
          }

          isExportingImage.value = true
          try {
            const scale = 2
            const padX = 24
            const headerH = 96
            const width = tree.svgWidth + padX * 2
            const height = tree.svgHeight + headerH + 24

            const canvas = document.createElement('canvas')
            canvas.width = width * scale
            canvas.height = height * scale
            const ctx = canvas.getContext('2d')
            ctx.scale(scale, scale)

            ctx.fillStyle = '#f8fafc'
            ctx.fillRect(0, 0, width, height)

            ctx.fillStyle = '#0f172a'
            ctx.font = 'bold 22px system-ui, -apple-system, "Microsoft JhengHei", sans-serif'
            ctx.textAlign = 'left'
            ctx.textBaseline = 'alphabetic'
            ctx.fillText(`${selectedCategory.value} · 複賽淘汰籤表結果圖`, padX, 40)

            ctx.fillStyle = '#b45309'
            ctx.font = '13px system-ui, -apple-system, "Microsoft JhengHei", sans-serif'
            ctx.fillText(
              `${tree.placementModeLabel} · 種子：${tree.seedSummary} · 勝方高亮 / 落敗灰階`,
              padX,
              68
            )

            const ox = padX
            const oy = headerH

            ;(tree.connectors || []).forEach((conn) => {
              ctx.save()
              ctx.strokeStyle = (conn.winnerSide || conn.hasWinner) ? '#10b981' : '#94a3b8'
              ctx.lineWidth = (conn.winnerSide || conn.hasWinner) ? 2.4 : 2
              ctx.beginPath()
              if (conn.type === 'bracket_pair') {
                const spineX = Math.min(conn.toBox.x - 14, Math.max(conn.fromTop.x, conn.fromBottom.x) + 22)
                ctx.moveTo(ox + conn.fromTop.x, oy + conn.fromTop.y)
                ctx.lineTo(ox + spineX, oy + conn.fromTop.y)
                ctx.lineTo(ox + spineX, oy + conn.fromBottom.y)
                ctx.lineTo(ox + conn.fromBottom.x, oy + conn.fromBottom.y)
                ctx.moveTo(ox + spineX, oy + conn.toBox.y)
                ctx.lineTo(ox + conn.toBox.x, oy + conn.toBox.y)
              } else if (conn.type === 'crown_line') {
                ctx.moveTo(ox + conn.fromX, oy + conn.fromY)
                ctx.lineTo(ox + conn.toX, oy + conn.toY)
              }
              ctx.stroke()
              ctx.restore()
            })

            ;(tree.placedSlots || []).forEach((slot) => {
              const sx = ox + slot.x
              const sy = oy + slot.y - slot.height / 2
              ctx.fillStyle = slot.isWinnerSlot ? '#ecfdf5' : (slot.isSeed ? '#fef3c7' : '#ffffff')
              ctx.strokeStyle = slot.isWinnerSlot ? '#059669' : (slot.isSeed ? '#b45309' : '#94a3b8')
              ctx.lineWidth = slot.isWinnerSlot ? 2 : 1.5
              drawRoundRectCanvas(ctx, sx, sy, slot.width, slot.height, 8)
              ctx.fill()
              ctx.stroke()

              ctx.fillStyle = slot.isWinnerSlot ? '#047857' : '#0f172a'
              ctx.font = slot.isWinnerSlot ? 'bold 12px system-ui, -apple-system, "Microsoft JhengHei", sans-serif' : '600 12px system-ui, -apple-system, "Microsoft JhengHei", sans-serif'
              ctx.textAlign = 'left'
              ctx.textBaseline = 'middle'
              ctx.fillText(slot.label, sx + 10, oy + slot.y + 0.5)
            })

            ;(tree.matchCards || []).forEach((card) => {
              const mx = ox + card.x
              const my = oy + card.y - card.height / 2
              ctx.fillStyle = card.isFinal ? '#fffbeb' : (card.winnerSide ? '#f0fdf4' : '#ffffff')
              ctx.strokeStyle = card.isFinal ? '#b45309' : (card.winnerSide ? '#059669' : '#0b4f6c')
              ctx.lineWidth = card.isFinal ? 2.2 : (card.winnerSide ? 2 : 1.5)
              drawRoundRectCanvas(ctx, mx, my, card.width, card.height, 10)
              ctx.fill()
              ctx.stroke()

              ctx.fillStyle = '#475569'
              ctx.font = 'bold 11px system-ui, -apple-system, "Microsoft JhengHei", sans-serif'
              ctx.textAlign = 'left'
              ctx.textBaseline = 'middle'
              ctx.fillText(`${card.label} · ${card.subLabel}`, mx + 10, oy + card.y - 14)

              ctx.font = 'bold 12px system-ui, -apple-system, "Microsoft JhengHei", sans-serif'
              const aColor = card.winnerSide === 'A' ? '#047857' : (card.winnerSide === 'B' ? '#94a3b8' : '#0f172a')
              const bColor = card.winnerSide === 'B' ? '#047857' : (card.winnerSide === 'A' ? '#94a3b8' : '#0f172a')
              const pairY = oy + card.y + 12

              ctx.fillStyle = aColor
              ctx.fillText(card.teamA, mx + 10, pairY)
              const aW = ctx.measureText(card.teamA).width

              ctx.fillStyle = '#64748b'
              ctx.fillText(' vs ', mx + 10 + aW, pairY)
              const vsW = ctx.measureText(' vs ').width

              ctx.fillStyle = bColor
              ctx.fillText(card.teamB, mx + 10 + aW + vsW, pairY)
            })

            const crown = tree.crownBox
            const cx = ox + crown.x
            const cy = oy + crown.y
            ctx.fillStyle = crown.hasChampion ? '#dcfce7' : '#fef9c3'
            ctx.strokeStyle = crown.hasChampion ? '#059669' : '#b45309'
            ctx.lineWidth = crown.hasChampion ? 2.5 : 2
            drawRoundRectCanvas(ctx, cx, cy, crown.width, crown.height, 10)
            ctx.fill()
            ctx.stroke()

            ctx.fillStyle = crown.hasChampion ? '#047857' : '#854d0e'
            ctx.font = 'bold 13px system-ui, -apple-system, "Microsoft JhengHei", sans-serif'
            ctx.textAlign = 'center'
            ctx.textBaseline = 'middle'
            ctx.fillText(`🏆 ${crown.championName}`, cx + crown.width / 2, cy + crown.height / 2 + 0.5)

            const dateTag = new Date().toISOString().slice(0, 10).replace(/-/g, '')
            triggerCanvasDownload(canvas, `複賽結果圖_${selectedCategory.value}_${dateTag}.png`)
            statusMessage.value = `🖼️ 已產出「${selectedCategory.value}」複賽淘汰籤表結果圖。`
          } catch (err) {
            console.error('產出複賽結果圖失敗:', err)
            alert(`產出複賽結果圖失敗：${err.message}`)
          } finally {
            isExportingImage.value = false
          }
}

const fetchRegisteredEntries = async () => {
          isLoading.value = true
          loadError.value = ''
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/registered-entries`)
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            const data = await res.json()
            registeredEntries.value = Array.isArray(data) ? data : []
            if (entriesInCategory.value.length === 0 && registeredEntries.value.length > 0) {
              const firstCat = registeredEntries.value[0].eventCategory
              if (firstCat) {
                selectedCategory.value = firstCat
                syncFormWithCategory(firstCat)
              }
            }
          } catch (err) {
            loadError.value = '無法載入已報名名單，請確認後端 API 是否已啟動。'
          } finally {
            isLoading.value = false
          }
}

const fetchDrawConfigsFromDb = async () => {
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/draw-configs?t=${Date.now()}`, {
              cache: 'no-store'
            })
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            const dbMap = await res.json()
            const cleanMap = dbMap && typeof dbMap === 'object' ? dbMap : {}
            drawConfigsByCategory.value = cleanMap
            saveLocalConfigs(cleanMap)
            syncFormWithCategory(selectedCategory.value)
          } catch (err) {
            console.warn('從資料庫讀取抽籤設定失敗:', err)
          }
}

const refreshPlayoffSection = async () => {
          if (isRefreshingPlayoff.value) return
          isRefreshingPlayoff.value = true
          try {
            await Promise.all([
              fetchDrawConfigsFromDb(),
              fetchMatchHistory()
            ])
            statusMessage.value = `🔄 已刷新「${selectedCategory.value}」複賽對戰與完賽狀態。`
          } finally {
            isRefreshingPlayoff.value = false
          }
}

const persistOnlyPrelimToDb = async (categoryConfig) => {
          isSavingDraw.value = true
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/draw-configs`, {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({
                eventCategory: categoryConfig.eventCategory,
                poolCount: categoryConfig.poolCount,
                roundMode: categoryConfig.roundMode,
                roundLabel: categoryConfig.roundLabel,
                isPlayoff: false,
                playoffConfig: categoryConfig.playoffConfig || null,
                pools: categoryConfig.pools || [],
                matches: categoryConfig.matches || []
              })
            })
            if (!res.ok) throw new Error(await res.text() || `HTTP ${res.status}`)
            const result = await res.json()
            return { ok: true, updatedAt: result.updatedAt }
          } catch (err) {
            return { ok: false, error: err.message }
          } finally {
            isSavingDraw.value = false
          }
}

const persistOnlyPlayoffToDb = async (categoryName, playoffMatches, categoryConfig) => {
          isSavingDraw.value = true
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/draw-configs`, {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({
                eventCategory: categoryName,
                poolCount: categoryConfig?.poolCount || poolCount.value || 1,
                roundMode: categoryConfig?.roundMode || roundMode.value || 'single',
                roundLabel: '複賽',
                isPlayoff: true,
                playoffConfig: categoryConfig?.playoffConfig || null,
                pools: [],
                matches: playoffMatches
              })
            })
            if (!res.ok) throw new Error(await res.text() || `HTTP ${res.status}`)
            return { ok: true }
          } catch (err) {
            return { ok: false, error: err.message }
          } finally {
            isSavingDraw.value = false
          }
}

const patchPlayoffTeamsOnlyInTimetables = async (categoryName, playoffMatches) => {
          if (!Array.isArray(playoffMatches) || playoffMatches.length === 0) return
          let localCache = {}
          try {
            localCache = JSON.parse(localStorage.getItem(STORAGE_TIMETABLE_KEY) || '{}') || {}
          } catch {
            localCache = {}
          }

          const byLabel = new Map()
          playoffMatches.forEach((pm, idx) => {
            const pNo = Number(pm.playoffNumber || idx + 1) || idx + 1
            const label = normalizePlayoffLabel(pm.poolName || pm.round, pNo)
            byLabel.set(label, { ...pm, poolName: label, round: label })
          })

          const keys = Array.from(new Set(['ALL', `cat_${categoryName}`, ...Object.keys(localCache)]))
          const nowLabel = new Date().toLocaleString('zh-TW', { hour12: false })

          for (const key of keys) {
            let meta = localCache[key] || null
            if (!meta || !Array.isArray(meta.rows) || meta.rows.length === 0) {
              try {
                const r = await fetch(`${apiBaseUrl}/api/matches/timetables?timetableKey=${encodeURIComponent(key)}`)
                if (r.ok) {
                  const d = await r.json()
                  if (d?.exists && Array.isArray(d.rows) && d.rows.length > 0) meta = d
                }
              } catch {
                // ignore
              }
            }
            if (!meta || !Array.isArray(meta.rows) || meta.rows.length === 0) continue

            let fallbackIdx = 0
            const nextRows = meta.rows.map((row) => ({
              ...row,
              cells: (Array.isArray(row.cells) ? row.cells : []).map((cell) => {
                if (!cell) return null
                const sameCat = !cell.eventCategory || cell.eventCategory === categoryName
                const isPlayoff =
                  String(cell.stageCode || '').toUpperCase() === 'PLAYOFF' ||
                  /複賽\s*\d*/.test(String(cell.poolName || cell.round || ''))
                if (!sameCat || !isPlayoff) return cell
                const label = normalizePlayoffLabel(cell.poolName || cell.round, fallbackIdx + 1)
                const rep = byLabel.get(label) || playoffMatches[fallbackIdx++]
                if (!rep) return cell
                const repLabel = normalizePlayoffLabel(rep.poolName || rep.round, fallbackIdx)
                return {
                  ...cell,
                  stageCode: 'PLAYOFF',
                  poolName: repLabel,
                  round: repLabel,
                  teamA: rep.teamA,
                  teamB: rep.teamB
                }
              })
            }))

            const payload = { ...meta, timetableKey: key, rows: nextRows, updatedAt: nowLabel }
            localCache[key] = payload
            try {
              await fetch(`${apiBaseUrl}/api/matches/timetables`, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify(payload)
              })
            } catch {
              // ignore
            }
          }

          try {
            localStorage.setItem(STORAGE_TIMETABLE_KEY, JSON.stringify(localCache))
          } catch {
            // ignore
          }
          timetableSyncNonce.value += 1
}

const buildRoundRobinMatches = (pools, category, roundText, mode) => {
          const matches = []
          let seq = 1
          for (const pool of pools) {
            const poolCode = String(pool.poolId || `pool_${seq}`).trim()
            const teams = pool.teams
            for (let i = 0; i < teams.length; i++) {
              for (let j = i + 1; j < teams.length; j++) {
                matches.push({
                  drawMatchId: `${category}_${poolCode}_m${seq++}`,
                  poolId: poolCode,
                  poolName: pool.poolName,
                  eventCategory: category,
                  stageType: 'prelim',
                  playoffRoundNumber: 0,
                  stageCode: 'PRELIM',
                  roundCode: 0,
                  bracketCode: poolCode.toUpperCase(),
                  round: `${pool.poolName} · ${roundText}`,
                  teamA: teams[i].displayTeamName,
                  teamB: teams[j].displayTeamName,
                  teamAEntryId: teams[i].entryId,
                  teamBEntryId: teams[j].entryId,
                  leg: 1
                })
              }
            }
            if (mode === 'double') {
              for (let i = 0; i < teams.length; i++) {
                for (let j = i + 1; j < teams.length; j++) {
                  matches.push({
                    drawMatchId: `${category}_${poolCode}_m${seq++}`,
                    poolId: poolCode,
                    poolName: pool.poolName,
                    eventCategory: category,
                    stageType: 'prelim',
                    playoffRoundNumber: 0,
                    stageCode: 'PRELIM',
                    roundCode: 0,
                    bracketCode: poolCode.toUpperCase(),
                    round: `${pool.poolName} · ${roundText}（次循環）`,
                    teamA: teams[j].displayTeamName,
                    teamB: teams[i].displayTeamName,
                    teamAEntryId: teams[j].entryId,
                    teamBEntryId: teams[i].entryId,
                    leg: 2
                  })
                }
              }
            }
          }
          return matches
}

const generateShuffledPools = (teams, count) => {
          const validPoolCount = Math.max(1, Math.min(Number(count) || 1, teams.length))
          const shuffled = shuffleArray(teams)
          const pools = Array.from({ length: validPoolCount }, (_, idx) => ({
            poolId: `pool_${idx + 1}`,
            poolName: getPoolLabel(idx),
            teams: []
          }))
          shuffled.forEach((team, index) => pools[index % validPoolCount].teams.push(team))
          return { validPoolCount, pools }
}

const runOnlyPrelimDraw = async () => {
          const cat = selectedCategory.value
          const teams = entriesInCategory.value
          if (teams.length < 2) return alert(`「${cat}」目前報名隊伍不足 2 組。`)
          const { validPoolCount, pools } = generateShuffledPools(teams, poolCount.value)
          poolCount.value = validPoolCount
          poolAdvanceMap.value = ensurePoolAdvanceDefaults(validPoolCount, poolAdvanceMap.value)
          const matches = buildRoundRobinMatches(pools, cat, roundLabel.value || '預賽 / 小組賽', roundMode.value)
          const existing = drawConfigsByCategory.value[cat] || {}
          const newConfig = {
            ...existing,
            eventCategory: cat,
            poolCount: validPoolCount,
            roundMode: roundMode.value,
            roundLabel: roundLabel.value || '預賽 / 小組賽',
            pools,
            matches,
            playoffConfig: buildPlayoffConfigPayload(drawnSeedKeys.value, drawnSlotOrderKeys.value),
            playoffMatches: existing.playoffMatches || [],
            updatedAt: new Date().toLocaleString('zh-TW', { hour12: false })
          }
          const dbRes = await persistOnlyPrelimToDb(newConfig)
          if (dbRes.ok) {
            await fetchDrawConfigsFromDb()
            statusMessage.value = `✅ 已完成「${cat}」預賽抽籤並存入資料庫。`
          } else {
            statusMessage.value = `⚠️ 寫入資料庫失敗：${dbRes.error}`
          }
}

const runPrelimAndPlayoffDraw = async () => {
          const cat = selectedCategory.value
          const teams = entriesInCategory.value
          if (teams.length < 2) return alert(`「${cat}」目前報名隊伍不足 2 組。`)
          const { validPoolCount, pools } = generateShuffledPools(teams, poolCount.value)
          poolCount.value = validPoolCount
          poolAdvanceMap.value = ensurePoolAdvanceDefaults(validPoolCount, poolAdvanceMap.value)
          const matches = buildRoundRobinMatches(pools, cat, roundLabel.value || '預賽 / 小組賽', roundMode.value)
          const safeSeeds = Math.max(0, Math.min(maxSelectableSeeds.value, Number(playoffSeedCount.value) || 0))
          const shuffledKeys = shuffleArray(qualifierSlotOptions.value.map(o => o.key))
          const freshSeedKeys = playoffPlacementMode.value === 'random_draw' ? shuffledKeys.slice(0, safeSeeds) : []
          const freshChallengerKeys = playoffPlacementMode.value === 'random_draw' ? shuffledKeys.slice(safeSeeds) : []
          drawnSeedKeys.value = freshSeedKeys
          drawnSlotOrderKeys.value = freshChallengerKeys
          const playoffConfig = buildPlayoffConfigPayload(freshSeedKeys, freshChallengerKeys)
          const playoffMatches = buildPlayoffBracketAndMatches(cat, qualifierSlotOptions.value, safeSeeds, freshSeedKeys, freshChallengerKeys, playoffPlacementMode.value).matches
          const newConfig = {
            eventCategory: cat,
            poolCount: validPoolCount,
            roundMode: roundMode.value,
            roundLabel: roundLabel.value || '預賽 / 小組賽',
            pools,
            matches,
            playoffConfig,
            playoffMatches
          }
          const dbRes = await persistOnlyPrelimToDb(newConfig)
          const poRes = await persistOnlyPlayoffToDb(cat, playoffMatches, newConfig)
          if (dbRes.ok && poRes.ok) {
            await fetchDrawConfigsFromDb()
            await patchPlayoffTeamsOnlyInTimetables(cat, playoffMatches)
            statusMessage.value = `✅ 已完成「${cat}」抽預賽＋複賽並同步時間表。`
          } else {
            statusMessage.value = `⚠️ 寫入資料庫失敗：${dbRes.error || poRes.error}`
          }
}

const runOnlyPlayoffDraw = async () => {
          const cat = selectedCategory.value
          const existing = drawConfigsByCategory.value[cat] || {}
          const safeSeeds = Math.max(0, Math.min(maxSelectableSeeds.value, Number(playoffSeedCount.value) || 0))
          let nextSeedKeys = []
          let nextChallengerKeys = []
          if (playoffPlacementMode.value === 'random_draw') {
            const shuffledAll = shuffleArray(qualifierSlotOptions.value.map(o => o.key))
            nextSeedKeys = shuffledAll.slice(0, safeSeeds)
            nextChallengerKeys = shuffledAll.slice(safeSeeds)
          }
          drawnSeedKeys.value = nextSeedKeys
          drawnSlotOrderKeys.value = nextChallengerKeys
          const playoffConfig = buildPlayoffConfigPayload(nextSeedKeys, nextChallengerKeys)
          const playoffMatches = buildPlayoffBracketAndMatches(cat, qualifierSlotOptions.value, safeSeeds, nextSeedKeys, nextChallengerKeys, playoffPlacementMode.value).matches
          const poRes = await persistOnlyPlayoffToDb(cat, playoffMatches, { ...existing, playoffConfig })
          if (poRes.ok) {
            await fetchDrawConfigsFromDb()
            await patchPlayoffTeamsOnlyInTimetables(cat, playoffMatches)
            statusMessage.value = `🏆 已更新「${cat}」複賽對戰，並保留時間表時段僅替換複賽隊伍。`
          } else {
            statusMessage.value = `⚠️ 複賽寫入失敗：${poRes.error}`
          }
}

const rebuildMatchesFromCurrentPools = async () => {
          const cfg = drawConfigsByCategory.value[selectedCategory.value]
          if (!cfg || !Array.isArray(cfg.pools)) return
          const matches = buildRoundRobinMatches(cfg.pools, selectedCategory.value, roundLabel.value || '預賽 / 小組賽', roundMode.value)
          const dbRes = await persistOnlyPrelimToDb({ ...cfg, matches, playoffConfig: buildPlayoffConfigPayload() })
          if (dbRes.ok) {
            await fetchDrawConfigsFromDb()
            statusMessage.value = `🔁 已依目前分組重算「${selectedCategory.value}」預賽對戰。`
          }
}

const clearCategoryDraw = async () => {
          const targetCat = selectedCategory.value
          if (!confirm(`確定要清除「${targetCat}」的抽籤與分組設定嗎？`)) return
          await fetch(`${apiBaseUrl}/api/matches/draw-configs?eventCategory=${encodeURIComponent(targetCat)}`, { method: 'DELETE' })
          await fetchDrawConfigsFromDb()
          statusMessage.value = `🗑️ 已清除「${targetCat}」抽籤設定。`
}

const handleCategoryChange = (cat) => {
          selectedCategory.value = cat
          statusMessage.value = ''
          syncFormWithCategory(cat)
}

const refreshAllData = async () => {
          localStorage.removeItem(STORAGE_DRAW_KEY)
          await Promise.all([
            fetchDrawConfigsFromDb(),
            fetchRegisteredEntries(),
            fetchRegistrationsRoster(),
            fetchMatchHistory()
          ])
}

const goBackToManager = () => router.push('/manager')

onMounted(async () => {
          poolAdvanceMap.value = ensurePoolAdvanceDefaults(poolCount.value)
          await refreshAllData()
})
</script>

<template>
    <div class="draw-page">
        <header class="draw-header">
            <div>
                <h1>🎲 賽程分組、彈性晉級與複賽支線設定</h1>
                <p>所有分組、對戰與複賽籤表皆以資料庫為準，支援複賽重抽不影響既有時間表時段</p>
            </div>
            <div class="header-actions">
                <button @click="isTimetableOpen = true" class="btn-timetable" type="button">📅 產生賽程時間表（含複賽）</button>
                <button @click="refreshAllData" :disabled="isLoading || isSavingDraw" class="btn-secondary" type="button">
                    {{ isLoading ? '⏳ 讀取中...' : '🔄 重新載入名單與抽籤' }}
                </button>
                <button @click="goBackToManager" class="btn-primary" type="button">← 返回管理端（Manager）</button>
            </div>
        </header>

        <div v-if="statusMessage" class="status-banner">{{ statusMessage }}</div>
        <div v-if="loadError" class="error-banner">{{ loadError }}</div>

        <section class="category-bar">
            <button v-for="cat in categories"
                    :key="cat"
                    type="button"
                    class="cat-pill"
                    :class="{ active: selectedCategory === cat }"
                    @click="handleCategoryChange(cat)">
                <span>{{ cat }}</span>
                <span class="cat-badge">{{ registeredEntries.filter(e => e.eventCategory === cat).length }} 隊</span>
                <span v-if="drawConfigsByCategory[cat]" class="drawn-dot">✓</span>
            </button>
        </section>

        <div class="draw-grid">
            <section class="panel">
                <div class="panel-top">
                    <h2>1. 「{{ selectedCategory }}」已報名名單（{{ entriesInCategory.length }} 隊）</h2>
                    <button type="button" class="btn-roster-hub" @click="openRosterModal(selectedCategory, 'pair')">
                        👥 配對與新增組別管理
                        <span v-if="unpairedCountInSelectedCategory > 0" class="pill-warn">{{ unpairedCountInSelectedCategory }} 待配</span>
                    </button>
                </div>

                <div v-if="entriesInCategory.length === 0" class="empty-box">此組別目前尚無已報名資料。</div>
                <div v-else class="entry-list">
                    <div v-for="(item, idx) in entriesInCategory" :key="getEntryKey(item, idx)" class="entry-item">
                        <span class="entry-index">#{{ idx + 1 }}</span>
                        <span class="entry-name">{{ item.displayTeamName }}</span>
                        <span class="status-tag" :class="`tone-${getPairingStatusTone(item).code}`">{{ getPairingStatusTone(item).label }}</span>
                    </div>
                </div>

                <hr class="divider" />

                <h2>2. 預賽分組、各組晉級數與複賽抽籤設定</h2>
                <div class="form-grid">
                    <div class="half-split-row full-span">
                        <div class="form-group">
                            <label for="pool-count">預賽分成幾組循環</label>
                            <input id="pool-count" v-model.number="poolCount" type="number" min="1" :max="Math.max(1, entriesInCategory.length)" class="input" />
                        </div>
                        <div class="form-group">
                            <label for="round-mode">組內循環方式</label>
                            <select id="round-mode" v-model="roundMode" class="input">
                                <option value="single">單循環（每隊交手 1 次）</option>
                                <option value="double">雙循環（每隊主客交手 2 次）</option>
                            </select>
                        </div>
                    </div>

                    <div class="form-group full-span">
                        <div class="advance-header-row">
                            <label>各組晉級名額（共計 {{ totalAdvancingFromPools }} 個晉級籤位）</label>
                            <div class="quick-set-btns">
                                <button type="button" class="mini-preset" @click="setAllPoolsAdvanceTo(1)">全部取 1</button>
                                <button type="button" class="mini-preset" @click="setAllPoolsAdvanceTo(2)">全部取 2</button>
                                <button type="button" class="mini-preset" @click="setAllPoolsAdvanceTo(3)">全部取 3</button>
                            </div>
                        </div>
                        <div class="pool-advance-grid">
                            <div v-for="p in previewPools" :key="p.poolId" class="pool-advance-item">
                                <span class="pool-adv-name">{{ p.poolName }}</span>
                                <input v-model.number="poolAdvanceMap[p.poolId]" type="number" min="0" :max="Math.max(1, p.teamCount || 8)" class="input advance-num-input" />
                            </div>
                        </div>
                    </div>

                    <div class="form-group">
                        <label for="playoff-seed-count">從晉級者中抽幾位當種子（直通）</label>
                        <input id="playoff-seed-count" v-model.number="playoffSeedCount" type="number" min="0" :max="maxSelectableSeeds" class="input" />
                    </div>

                    <div class="form-group">
                        <label for="playoff-placement-mode">複賽對戰決定方式</label>
                        <select id="playoff-placement-mode" v-model="playoffPlacementMode" class="input">
                            <option value="random_draw">抽的（隨機抽籤決定種子與位置）</option>
                            <option value="by_rank">排的（各組第1名錯開 · 對別組第2名）</option>
                        </select>
                    </div>
                </div>

                <div class="draw-mode-group">
                    <div class="draw-mode-label">選擇抽籤範圍</div>
                    <div class="draw-primary-btns">
                        <button @click="runOnlyPrelimDraw" :disabled="isSavingDraw" class="btn-draw-prelim" type="button">🎲 只抽預賽</button>
                        <button @click="runPrelimAndPlayoffDraw" :disabled="isSavingDraw" class="btn-draw-both" type="button">🎲 抽預賽＋複賽</button>
                        <button @click="runOnlyPlayoffDraw" :disabled="isSavingDraw" class="btn-draw-playoff" type="button">🏆 只抽複賽</button>
                    </div>
                </div>

                <div class="action-buttons">
                    <button v-if="currentConfig?.matches?.length" @click="rebuildMatchesFromCurrentPools" :disabled="isSavingDraw" class="btn-outline" type="button">🔁 依目前分組重算預賽對戰</button>
                    <button v-if="currentConfig" @click="clearCategoryDraw" :disabled="isSavingDraw" class="btn-danger-outline" type="button">清除此組抽籤</button>
                </div>
            </section>

            <section class="panel">
                <div class="panel-top">
                    <h2>3. 「{{ selectedCategory }}」資料庫抽籤與對戰預覽</h2>
                    <span v-if="currentConfig" class="meta-time">更新：{{ currentConfig.updatedAt }}</span>
                </div>

                <div v-if="!currentConfig" class="empty-box">資料庫尚無「{{ selectedCategory }}」抽籤紀錄。</div>

                <template v-else>
                    <div v-if="currentConfig.pools?.length" class="pools-grid">
                        <div v-for="pool in currentConfig.pools" :key="pool.poolId" class="pool-card">
                            <div class="pool-title"><strong>{{ pool.poolName }}</strong></div>
                            <ol class="pool-teams">
                                <li v-for="(t, tIdx) in pool.teams"
                                    :key="t.entryId || t.displayTeamName"
                                    :style="{ color: PLAYER_COLORS[tIdx % PLAYER_COLORS.length], fontWeight: 700 }">
                                    {{ t.displayTeamName }}
                                </li>
                            </ol>
                        </div>
                    </div>

                    <div class="heading-with-action">
                        <h3 class="matches-heading">預賽循環幾何圖</h3>
                        <button type="button"
                                class="btn-export-img"
                                :disabled="isExportingImage"
                                @click="exportPrelimResultImage">
                            🖼️ 產出初賽結果圖
                        </button>
                    </div>
                    <div class="diagram-grid">
                        <div v-for="dp in prelimDiagramPools" :key="dp.poolId" class="diagram-card">
                            <div class="diagram-card-head">
                                <strong>{{ dp.poolName }}</strong>
                                <span>取 {{ dp.advanceCount }} 名晉級</span>
                            </div>
                            <svg viewBox="0 0 440 320" class="cycle-svg">
                                <defs>
                                    <linearGradient v-for="edge in dp.geometry.edges"
                                                    :key="`grad-${edge.from}-${edge.to}`"
                                                    :id="`edge-grad-${dp.poolId}-${edge.from}-${edge.to}`"
                                                    gradientUnits="userSpaceOnUse"
                                                    :x1="edge.x1" :y1="edge.y1" :x2="edge.x2" :y2="edge.y2">
                                        <stop offset="0%" :stop-color="edge.colorA" stop-opacity="0.72" />
                                        <stop offset="100%" :stop-color="edge.colorB" stop-opacity="0.72" />
                                    </linearGradient>
                                </defs>

                                <g v-for="edge in dp.geometry.edges" :key="`line-${edge.from}-${edge.to}`">
                                    <line :x1="edge.x1" :y1="edge.y1" :x2="edge.x2" :y2="edge.y2"
                                          :stroke="`url(#edge-grad-${dp.poolId}-${edge.from}-${edge.to})`"
                                          stroke-width="2.2"
                                          :stroke-dasharray="edge.isDiagonal ? '4 3' : null" />
                                </g>

                                <g v-for="edge in dp.geometry.edges" :key="`badge-${edge.from}-${edge.to}`">
                                    <g :transform="`translate(${edge.midX}, ${edge.midY})`">
                                        <rect x="-27" y="-11" width="54" height="22" rx="6" class="cycle-score-pill" />
                                        <text x="0" y="4" text-anchor="middle" class="cycle-score-inline">
                                            <tspan :fill="edge.colorA">{{ edge.scoreA }}</tspan>
                                            <tspan fill="#475569">:</tspan>
                                            <tspan :fill="edge.colorB">{{ edge.scoreB }}</tspan>
                                        </text>
                                    </g>
                                </g>

                                <g v-for="node in dp.geometry.nodes" :key="`node-${node.index}`">
                                    <circle :cx="node.x" :cy="node.y" r="15" :fill="node.color" />
                                    <text :x="node.x" :y="node.y + 4" text-anchor="middle" class="cycle-node-idx">{{ node.index + 1 }}</text>
                                    <text :x="node.labelX" :y="node.labelY" :text-anchor="node.anchor"
                                          :fill="node.color" class="cycle-node-label">{{ node.name }}</text>
                                </g>
                            </svg>
                            <div v-if="poolStandingsById[dp.poolId]?.rankedTeams?.length" class="standings-mini">
                                <div v-for="(row, rIdx) in poolStandingsById[dp.poolId].rankedTeams" :key="row.teamName" class="standing-row">
                                    <span>#{{ rIdx + 1 }} {{ row.teamName }}</span>
                                    <span>{{ row.wins }}勝 · 局差{{ row.setDiff }} · 分差{{ row.pointDiff }}</span>
                                </div>
                            </div>
                        </div>
                    </div>

                    <h3 class="matches-heading">預賽循環對戰（共 {{ currentConfig.matches?.length || 0 }} 場）</h3>
                    <div class="matches-list">
                        <div v-for="(m, idx) in (currentConfig.matches || [])" :key="m.drawMatchId" class="match-item">
                            <span class="match-num">第 {{ idx + 1 }} 場</span>
                            <span class="match-pool-tag">{{ m.poolName }}</span>
                            <span class="match-pair"><strong>{{ m.teamA }}</strong> <em class="vs">VS</em> <strong>{{ m.teamB }}</strong></span>
                            <template v-if="getPrelimMatchScoreInfo(m)">
                                <span class="match-score-pill">{{ getPrelimMatchScoreInfo(m).scoreText }}</span>
                                <span v-if="getPrelimMatchScoreInfo(m).winner" class="match-winner-pill">勝：{{ getPrelimMatchScoreInfo(m).winner }}</span>
                            </template>
                            <span v-else class="match-pending-pill">待賽</span>
                        </div>
                    </div>

                    <div class="heading-with-action">
                        <h3 class="matches-heading playoff-heading">
                            複賽淘汰籤表（{{ playoffTournamentTree.placementModeLabel }} · 種子：{{ playoffTournamentTree.seedSummary }}）
                            <span class="legend-chip win">■ 勝方高亮</span>
                            <span class="legend-chip lose">■ 落敗灰階</span>
                        </h3>
                        <button type="button"
                                class="btn-export-img playoff"
                                :disabled="isExportingImage"
                                @click="exportPlayoffResultImage">
                            🖼️ 產出複賽結果圖
                        </button>
                    </div>
                    <div class="bracket-scroll">
                        <svg :width="playoffTournamentTree.svgWidth" :height="playoffTournamentTree.svgHeight" class="bracket-svg">
                            <g v-for="conn in playoffTournamentTree.connectors" :key="conn.id">
                                <path v-if="conn.type === 'bracket_pair'"
                                      :d="buildPairBracketPath(conn)"
                                      :class="['bracket-line', { 'is-decided': Boolean(conn.winnerSide) }]"
                                      fill="none" />
                                <line v-else-if="conn.type === 'crown_line'"
                                      :x1="conn.fromX" :y1="conn.fromY" :x2="conn.toX" :y2="conn.toY"
                                      :class="['bracket-line', { 'is-decided': conn.hasWinner }]" />
                            </g>
                            <g v-for="slot in playoffTournamentTree.placedSlots" :key="slot.id">
                                <rect :x="slot.x" :y="slot.y - slot.height / 2" :width="slot.width" :height="slot.height" rx="8"
                                      :class="['slot-rect', { 'is-seed': slot.isSeed && !slot.isWinnerSlot, 'is-winner': slot.isWinnerSlot }]" />
                                <text :x="slot.x + 10" :y="slot.y + 4"
                                      :class="['slot-text', { 'is-winner': slot.isWinnerSlot }]">{{ slot.label }}</text>
                            </g>
                            <g v-for="card in playoffTournamentTree.matchCards" :key="card.id">
                                <rect :x="card.x" :y="card.y - card.height / 2" :width="card.width" :height="card.height" rx="10"
                                      :class="['match-rect', { 'is-final': card.isFinal, 'is-decided': Boolean(card.winnerSide) }]" />
                                <text :x="card.x + 10" :y="card.y - 14" class="match-rect-title">{{ card.label }} · {{ card.subLabel }}</text>
                                <text :x="card.x + 10" :y="card.y + 12" class="match-rect-pair">
                                    <tspan :class="card.winnerSide === 'A' ? 'team-win' : (card.winnerSide === 'B' ? 'team-lose' : 'team-neutral')">{{ card.teamA }}</tspan>
                                    <tspan class="vs-svg"> vs </tspan>
                                    <tspan :class="card.winnerSide === 'B' ? 'team-win' : (card.winnerSide === 'A' ? 'team-lose' : 'team-neutral')">{{ card.teamB }}</tspan>
                                </text>
                            </g>
                            <g v-if="playoffTournamentTree.matchCards.length > 0">
                                <rect :x="playoffTournamentTree.crownBox.x" :y="playoffTournamentTree.crownBox.y"
                                      :width="playoffTournamentTree.crownBox.width" :height="playoffTournamentTree.crownBox.height"
                                      rx="10" :class="['crown-rect', { 'has-champion': playoffTournamentTree.crownBox.hasChampion }]" />
                                <text :x="playoffTournamentTree.crownBox.x + playoffTournamentTree.crownBox.width / 2"
                                      :y="playoffTournamentTree.crownBox.y + 39"
                                      text-anchor="middle" class="crown-text">🏆 {{ playoffTournamentTree.crownBox.championName }}</text>
                            </g>
                        </svg>
                    </div>

                    <div class="heading-with-action">
                        <h3 class="matches-heading playoff-heading">複賽對戰安排（共 {{ currentConfig.playoffMatches?.length || 0 }} 場）</h3>
                        <button type="button"
                                class="btn-outline btn-sm"
                                :disabled="isRefreshingPlayoff || isLoading || isSavingDraw"
                                @click="refreshPlayoffSection">
                            {{ isRefreshingPlayoff ? '⏳ 刷新中...' : '🔄 刷新對戰' }}
                        </button>
                    </div>
                    <div class="matches-list">
                        <div v-for="(pm, pIdx) in (currentConfig.playoffMatches || [])"
                             :key="pm.drawMatchId"
                             :class="['match-item playoff-item', { 'is-decided': Boolean(getPlayoffMatchScoreInfo(pm, pIdx)?.winnerSide) }]">
                            <span class="match-num">{{ pm.poolName || `複賽${pm.playoffNumber || (pIdx + 1)}` }}</span>
                            <span class="match-pair">
                                <strong :class="{
                  'name-win': getPlayoffMatchScoreInfo(pm, pIdx)?.winnerSide === 'A',
                  'name-lose': getPlayoffMatchScoreInfo(pm, pIdx)?.winnerSide === 'B'
                }">{{ pm.teamA }}</strong>
                                <em class="vs">VS</em>
                                <strong :class="{
                  'name-win': getPlayoffMatchScoreInfo(pm, pIdx)?.winnerSide === 'B',
                  'name-lose': getPlayoffMatchScoreInfo(pm, pIdx)?.winnerSide === 'A'
                }">{{ pm.teamB }}</strong>
                            </span>
                            <template v-if="getPlayoffMatchScoreInfo(pm, pIdx)">
                                <span class="match-score-pill">{{ getPlayoffMatchScoreInfo(pm, pIdx).scoreText }}</span>
                                <span v-if="getPlayoffMatchScoreInfo(pm, pIdx).winner" class="match-winner-pill">
                                    勝：{{ getPlayoffMatchScoreInfo(pm, pIdx).winner }}
                                </span>
                            </template>
                            <span v-else class="match-pending-pill">待賽</span>
                        </div>
                    </div>
                </template>
            </section>
        </div>

        <!-- ==================== 報名總表、配對與新增組別管理 Modal ==================== -->
        <div v-if="rosterModalOpen" class="modal-backdrop" @click.self="closeRosterModal">
            <div class="modal-card">
                <div class="modal-head">
                    <div>
                        <h3>👥 報名總表、配對與新增組別管理</h3>
                        <p class="modal-subtitle">先選組別再切功能分頁：雙打配對、新增/補報組別、全體報名總表</p>
                    </div>
                    <div class="modal-head-actions">
                        <button type="button" class="btn-outline" @click="exportRegistrationsExcel">📊 匯出 Excel</button>
                        <button type="button" class="btn-close" @click="closeRosterModal">✕</button>
                    </div>
                </div>

                <!-- 頂部 KPI 摘要卡 -->
                <div class="modal-kpi-grid">
                    <div class="kpi-card">
                        <span class="kpi-label">全體報名人數</span>
                        <strong class="kpi-value">{{ allPlayersSummary.length }} 人</strong>
                        <span class="kpi-sub">男 {{ malePlayersCount }} · 女 {{ femalePlayersCount }}</span>
                    </div>
                    <div class="kpi-card">
                        <span class="kpi-label">「{{ modalActiveCategory }}」已配對</span>
                        <strong class="kpi-value text-ok">{{ isCurrentModalSingles ? modalEntriesInCategory.length : modalPairedEntries.length }} {{ isCurrentModalSingles ? '人' : '組' }}</strong>
                        <span class="kpi-sub">{{ isCurrentModalSingles ? '單打項目' : '可拆組或移除' }}</span>
                    </div>
                    <div class="kpi-card">
                        <span class="kpi-label">「{{ modalActiveCategory }}」待配對</span>
                        <strong class="kpi-value" :class="{ 'text-warn': modalUnpairedEntries.length > 0 }">
                            {{ isCurrentModalSingles ? 0 : modalUnpairedEntries.length }} 人
                        </strong>
                        <span class="kpi-sub">{{ isCurrentModalSingles ? '無需配對' : '需選擇搭檔完成配對' }}</span>
                    </div>
                    <div class="kpi-card">
                        <span class="kpi-label">尚未報此組別</span>
                        <strong class="kpi-value">{{ unregisteredForModalCategory.length }} 人</strong>
                        <span class="kpi-sub">可一鍵帶入補報</span>
                    </div>
                </div>

                <div v-if="modalFeedback.text" :class="['modal-feedback', modalFeedback.type]">{{ modalFeedback.text }}</div>

                <!-- Step 1: 組別切換 -->
                <div class="modal-step-bar">
                    <span class="step-badge">組別</span>
                    <div class="modal-cat-tabs">
                        <button v-for="cat in categories"
                                :key="cat"
                                type="button"
                                class="mini-tab"
                                :class="{ active: modalActiveCategory === cat }"
                                @click="modalActiveCategory = cat">
                            {{ cat }}
                            <span class="tab-count">{{ registeredEntries.filter(e => e.eventCategory === cat).length }}</span>
                        </button>
                    </div>
                </div>

                <!-- Step 2: 功能分頁切換 -->
                <div class="modal-mode-tabs">
                    <button type="button"
                            class="mode-tab"
                            :class="{ active: modalActiveTab === 'pair' }"
                            @click="modalActiveTab = 'pair'">
                        🤝 雙打配對管理
                        <span v-if="!isCurrentModalSingles && modalUnpairedEntries.length > 0" class="tab-alert">{{ modalUnpairedEntries.length }}</span>
                    </button>
                    <button type="button"
                            class="mode-tab"
                            :class="{ active: modalActiveTab === 'add' }"
                            @click="modalActiveTab = 'add'">
                        ➕ 新增／補報組別
                    </button>
                    <button type="button"
                            class="mode-tab"
                            :class="{ active: modalActiveTab === 'roster' }"
                            @click="modalActiveTab = 'roster'">
                        📋 報名人員總表（{{ allPlayersSummary.length }}）
                    </button>
                </div>

                <!-- Tab 1: 雙打配對管理 -->
                <div v-if="modalActiveTab === 'pair'" class="modal-tab-panel">
                    <div class="rule-banner">
                        <strong>配對規則：</strong>{{ doublesRuleHint }}
                    </div>

                    <div v-if="isCurrentModalSingles" class="empty-box">
                        「{{ modalActiveCategory }}」為單打項目，不需要進行雙打配對。若要新增或刪除選手，請切換至「新增／補報組別」或「報名人員總表」。
                    </div>

                    <div v-else class="pair-columns">
                        <div class="pair-col">
                            <div class="pair-col-head">
                                <h4>⏳ 待配對名單（{{ modalUnpairedEntries.length }}）</h4>
                                <span class="col-hint">選搭檔後按「配對」</span>
                            </div>
                            <div v-if="modalUnpairedEntries.length === 0" class="empty-mini">目前沒有待配對人員</div>
                            <div v-for="(entry, idx) in modalUnpairedEntries"
                                 :key="getEntryKey(entry, idx)"
                                 class="pair-card">
                                <div class="pair-card-info">
                                    <strong class="pair-name">{{ entry.displayTeamName }}</strong>
                                    <span class="gender-tag" :class="`g-${resolveEntryGender(entry) || 'unknown'}`">
                                        {{ resolveEntryGender(entry) || '未標示' }}
                                    </span>
                                    <span v-if="entry.pairingCode || entry.partnerCode" class="code-tag">
                                        碼：{{ entry.pairingCode || entry.partnerCode }}
                                    </span>
                                </div>
                                <div class="pair-actions">
                                    <select v-model="quickPairTargets[getEntryKey(entry, idx)]" class="input input-sm pair-select">
                                        <option value="">選擇搭檔...</option>
                                        <option v-for="(cand, cIdx) in getPartnerCandidatesFor(entry, getEntryKey(entry, idx))"
                                                :key="getEntryKey(cand, cIdx)"
                                                :value="getEntryKey(cand, cIdx)">
                                            {{ cand.displayTeamName }}（{{ resolveEntryGender(cand) || '未標示' }}）
                                        </option>
                                    </select>
                                    <button type="button"
                                            class="btn-primary btn-sm"
                                            :disabled="isActionSubmitting || !quickPairTargets[getEntryKey(entry, idx)]"
                                            @click="pairWithSelectedPartner(entry, idx)">
                                        配對
                                    </button>
                                    <button type="button"
                                            class="btn-danger-outline btn-sm"
                                            :disabled="isActionSubmitting"
                                            @click="deleteTeamOrEntry(entry)">
                                        移除
                                    </button>
                                </div>
                            </div>
                        </div>

                        <div class="pair-col">
                            <div class="pair-col-head">
                                <h4>✅ 已配對隊伍（{{ modalPairedEntries.length }}）</h4>
                                <span class="col-hint">拆組會讓兩人回到待配對</span>
                            </div>
                            <div v-if="modalPairedEntries.length === 0" class="empty-mini">尚無已配對隊伍</div>
                            <div v-for="(entry, idx) in modalPairedEntries"
                                 :key="getEntryKey(entry, idx)"
                                 class="pair-card paired">
                                <div class="pair-card-info">
                                    <span class="pair-seq">#{{ idx + 1 }}</span>
                                    <strong class="pair-name">{{ entry.displayTeamName }}</strong>
                                </div>
                                <div class="pair-actions">
                                    <button type="button"
                                            class="btn-outline btn-sm"
                                            :disabled="isActionSubmitting"
                                            @click="unpairTeamEntry(entry)">
                                        拆組
                                    </button>
                                    <button type="button"
                                            class="btn-danger-outline btn-sm"
                                            :disabled="isActionSubmitting"
                                            @click="deleteTeamOrEntry(entry)">
                                        刪組合
                                    </button>
                                </div>
                            </div>
                        </div>
                    </div>
                </div>

                <!-- Tab 2: 新增／補報組別 -->
                <div v-else-if="modalActiveTab === 'add'" class="modal-tab-panel">
                    <div class="add-layout">
                        <div class="add-card">
                            <h4>步驟 1：選擇尚未報「{{ modalActiveCategory }}」的選手（可點選帶入）</h4>
                            <div v-if="unregisteredForModalCategory.length === 0" class="empty-mini">
                                總表內所有選手都已報此組別，或可直接在右側輸入新選手姓名。
                            </div>
                            <div v-else class="chip-row">
                                <button v-for="pl in unregisteredForModalCategory"
                                        :key="pl.key"
                                        type="button"
                                        class="player-chip"
                                        :class="{ active: quickAddForm.selectedPlayerKey === pl.key }"
                                        @click="pickUnregisteredPlayer(pl)">
                                    <span>{{ pl.name }}</span>
                                    <small>{{ pl.gender }} · Lv.{{ pl.skillLevel }}</small>
                                </button>
                            </div>
                        </div>

                        <div class="add-card">
                            <h4>步驟 2：填寫資料與勾選要加入的組別</h4>
                            <div class="add-form-grid">
                                <div class="form-group">
                                    <label>選手姓名</label>
                                    <input v-model="quickAddForm.name" type="text" placeholder="例如：王小明" class="input input-sm" />
                                </div>
                                <div class="form-group">
                                    <label>性別</label>
                                    <select v-model="quickAddForm.gender" class="input input-sm">
                                        <option value="男">男</option>
                                        <option value="女">女</option>
                                    </select>
                                </div>
                                <div class="form-group">
                                    <label>羽球級數</label>
                                    <input v-model.number="quickAddForm.skillLevel" type="number" min="1" max="18" class="input input-sm" />
                                </div>
                                <div class="form-group full-span">
                                    <label>參加組別（可複選）</label>
                                    <div class="cat-checks">
                                        <label v-for="cat in DEFAULT_CATEGORIES" :key="cat" class="check-pill">
                                            <input type="checkbox" :value="cat" v-model="quickAddForm.targetCategories" />
                                            <span>{{ cat }}</span>
                                        </label>
                                    </div>
                                </div>
                            </div>
                            <div class="add-submit-row">
                                <button type="button"
                                        class="btn-primary"
                                        :disabled="isActionSubmitting || !quickAddForm.name.trim() || quickAddForm.targetCategories.length === 0"
                                        @click="submitQuickAddCategories">
                                    ＋ 確認加入組別
                                </button>
                            </div>
                        </div>
                    </div>
                </div>

                <!-- Tab 3: 報名人員總表 -->
                <div v-else class="modal-tab-panel">
                    <div class="modal-summary-bar">
                        <span class="summary-note">顯示 {{ filteredAllPlayersSummary.length }} / {{ allPlayersSummary.length }} 位選手</span>
                        <div class="filter-controls">
                            <input v-model="rosterSearchKeyword" type="text" placeholder="搜尋姓名或組別..." class="input input-sm" />
                            <select v-model="rosterGenderFilter" class="input input-sm">
                                <option value="all">全部性別</option>
                                <option value="男">男</option>
                                <option value="女">女</option>
                            </select>
                        </div>
                    </div>

                    <div class="roster-table-wrap">
                        <table class="roster-table">
                            <thead>
                                <tr>
                                    <th style="width: 56px;">#</th>
                                    <th>姓名</th>
                                    <th style="width: 72px;">性別</th>
                                    <th style="width: 72px;">級數</th>
                                    <th>參加組別</th>
                                    <th style="width: 88px;">操作</th>
                                </tr>
                            </thead>
                            <tbody>
                                <tr v-if="filteredAllPlayersSummary.length === 0">
                                    <td colspan="6" class="empty-td">查無符合條件的選手資料</td>
                                </tr>
                                <tr v-for="(pl, pIdx) in filteredAllPlayersSummary" :key="pl.key">
                                    <td>{{ pIdx + 1 }}</td>
                                    <td><strong>{{ pl.name }}</strong></td>
                                    <td>
                                        <span class="gender-tag" :class="`g-${normalizeGender(pl.gender) || 'unknown'}`">
                                            {{ normalizeGender(pl.gender) || '未標示' }}
                                        </span>
                                    </td>
                                    <td>{{ pl.skillLevel }}</td>
                                    <td>
                                        <div class="cat-tag-list">
                                            <span v-for="c in pl.categoriesList" :key="c" class="cat-mini-tag">{{ c }}</span>
                                            <span v-if="pl.categoriesList.length === 0" class="muted-text">尚無組別</span>
                                        </div>
                                    </td>
                                    <td>
                                        <button v-if="pl.registrationId"
                                                type="button"
                                                class="btn-danger-outline btn-sm"
                                                :disabled="isActionSubmitting"
                                                @click="deletePlayerFromRoster(pl)">
                                            刪人員
                                        </button>
                                    </td>
                                </tr>
                            </tbody>
                        </table>
                    </div>
                </div>
            </div>
        </div>

        <ScheduleTimetableModal :open="isTimetableOpen"
                                :draw-configs="drawConfigsByCategory"
                                :match-history="matchHistory"
                                :default-court-count="4"
                                :sync-nonce="timetableSyncNonce"
                                :allow-dispatch="false"
                                @close="isTimetableOpen = false" />
    </div>
</template>

<style scoped>
    .draw-page {
        max-width: 1440px;
        margin: 0 auto;
        padding: 20px;
        color: #0f172a;
        font-family: system-ui, -apple-system, sans-serif;
    }

    .draw-header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 16px;
        flex-wrap: wrap;
        margin-bottom: 16px;
    }

        .draw-header h1 {
            margin: 0;
            font-size: 24px;
        }

        .draw-header p {
            margin: 4px 0 0;
            color: #64748b;
            font-size: 14px;
        }

    .header-actions {
        display: flex;
        gap: 10px;
        flex-wrap: wrap;
    }

    .status-banner {
        background: #ecfdf5;
        border: 1px solid #6ee7b7;
        color: #065f46;
        padding: 10px 14px;
        border-radius: 10px;
        margin-bottom: 14px;
    }

    .error-banner {
        background: #fef2f2;
        border: 1px solid #fca5a5;
        color: #991b1b;
        padding: 10px 14px;
        border-radius: 10px;
        margin-bottom: 14px;
    }

    .category-bar {
        display: flex;
        gap: 8px;
        flex-wrap: wrap;
        margin-bottom: 16px;
    }

    .cat-pill {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        padding: 8px 14px;
        border-radius: 999px;
        border: 1px solid #cbd5e1;
        background: #fff;
        cursor: pointer;
        font-weight: 600;
    }

        .cat-pill.active {
            background: #0f172a;
            color: #fff;
            border-color: #0f172a;
        }

    .cat-badge {
        font-size: 12px;
        opacity: 0.8;
    }

    .drawn-dot {
        color: #10b981;
        font-weight: 700;
    }

    .draw-grid {
        display: grid;
        grid-template-columns: minmax(380px, 1fr) minmax(480px, 1.35fr);
        gap: 18px;
        align-items: start;
    }

    @media (max-width: 1080px) {
        .draw-grid {
            grid-template-columns: 1fr;
        }
    }

    .panel {
        background: #fff;
        border: 1px solid #e2e8f0;
        border-radius: 14px;
        padding: 18px;
        box-shadow: 0 1px 3px rgba(15, 23, 42, 0.05);
    }

    .panel-top {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 10px;
        flex-wrap: wrap;
        margin-bottom: 12px;
    }

    .panel h2 {
        margin: 0;
        font-size: 18px;
    }

    .meta-time {
        font-size: 12px;
        color: #64748b;
    }

    .divider {
        border: 0;
        border-top: 1px solid #e2e8f0;
        margin: 18px 0;
    }

    .entry-list {
        display: grid;
        gap: 6px;
        max-height: 260px;
        overflow-y: auto;
    }

    .entry-item {
        display: flex;
        align-items: center;
        gap: 8px;
        padding: 8px 10px;
        border: 1px solid #f1f5f9;
        border-radius: 8px;
        background: #f8fafc;
        font-size: 14px;
    }

    .entry-index {
        color: #64748b;
        font-weight: 600;
    }

    .entry-name {
        flex: 1;
        font-weight: 500;
    }

    .status-tag {
        font-size: 12px;
        padding: 2px 8px;
        border-radius: 999px;
        font-weight: 600;
    }

    .tone-paired {
        background: #dcfce7;
        color: #166534;
    }

    .tone-singles {
        background: #e0f2fe;
        color: #075985;
    }

    .tone-pending_code {
        background: #fef3c7;
        color: #92400e;
    }

    .tone-unpaired {
        background: #fee2e2;
        color: #991b1b;
    }

    .pill-warn {
        margin-left: 6px;
        background: #fee2e2;
        color: #991b1b;
        padding: 1px 6px;
        border-radius: 999px;
        font-size: 12px;
    }

    .form-grid {
        display: grid;
        grid-template-columns: 1fr 1fr;
        gap: 12px;
    }

    .full-span {
        grid-column: 1 / -1;
    }

    .half-split-row {
        display: grid;
        grid-template-columns: 1fr 1fr;
        gap: 12px;
    }

    .form-group {
        display: flex;
        flex-direction: column;
        gap: 6px;
    }

        .form-group label {
            font-size: 13px;
            font-weight: 600;
            color: #334155;
        }

    .input {
        padding: 8px 10px;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        font-size: 14px;
        background: #fff;
    }

    .input-sm {
        padding: 6px 8px;
        font-size: 13px;
    }

    .advance-header-row {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 8px;
        flex-wrap: wrap;
    }

    .quick-set-btns {
        display: flex;
        gap: 6px;
    }

    .mini-preset {
        padding: 3px 8px;
        font-size: 12px;
        border-radius: 6px;
        border: 1px solid #cbd5e1;
        background: #f8fafc;
        cursor: pointer;
    }

    .pool-advance-grid {
        display: grid;
        grid-template-columns: repeat(auto-fill, minmax(110px, 1fr));
        gap: 8px;
    }

    .pool-advance-item {
        display: flex;
        flex-direction: column;
        gap: 4px;
        padding: 8px;
        border: 1px solid #e2e8f0;
        border-radius: 8px;
        background: #f8fafc;
    }

    .pool-adv-name {
        font-size: 12px;
        font-weight: 600;
    }

    .draw-mode-group {
        margin-top: 14px;
    }

    .draw-mode-label {
        font-size: 13px;
        font-weight: 600;
        color: #334155;
        margin-bottom: 8px;
    }

    .draw-primary-btns {
        display: grid;
        grid-template-columns: repeat(3, 1fr);
        gap: 8px;
    }

    .action-buttons {
        display: flex;
        gap: 8px;
        flex-wrap: wrap;
        margin-top: 12px;
    }

    button {
        font-family: inherit;
    }

    .btn-primary {
        background: #0f172a;
        color: #fff;
        border: 0;
        padding: 8px 14px;
        border-radius: 8px;
        cursor: pointer;
        font-weight: 600;
    }

    .btn-secondary {
        background: #e2e8f0;
        color: #0f172a;
        border: 0;
        padding: 8px 14px;
        border-radius: 8px;
        cursor: pointer;
        font-weight: 600;
    }

    .btn-timetable {
        background: #0284c7;
        color: #fff;
        border: 0;
        padding: 8px 14px;
        border-radius: 8px;
        cursor: pointer;
        font-weight: 600;
    }

    .btn-roster-hub {
        background: #eff6ff;
        color: #0b4f6c;
        border: 1px solid #bfdbfe;
        padding: 6px 12px;
        border-radius: 8px;
        cursor: pointer;
        font-weight: 600;
        font-size: 13px;
    }

    .btn-draw-prelim {
        background: #0b4f6c;
        color: #fff;
        border: 0;
        padding: 10px 12px;
        border-radius: 8px;
        cursor: pointer;
        font-weight: 700;
    }

    .btn-draw-both {
        background: #059669;
        color: #fff;
        border: 0;
        padding: 10px 12px;
        border-radius: 8px;
        cursor: pointer;
        font-weight: 700;
    }

    .btn-draw-playoff {
        background: #b45309;
        color: #fff;
        border: 0;
        padding: 10px 12px;
        border-radius: 8px;
        cursor: pointer;
        font-weight: 700;
    }

    .btn-outline {
        background: #fff;
        color: #0f172a;
        border: 1px solid #cbd5e1;
        padding: 7px 12px;
        border-radius: 8px;
        cursor: pointer;
        font-weight: 600;
    }

    .btn-danger-outline {
        background: #fff;
        color: #d90429;
        border: 1px solid #fecaca;
        padding: 7px 12px;
        border-radius: 8px;
        cursor: pointer;
        font-weight: 600;
    }

    .btn-sm {
        padding: 5px 10px;
        font-size: 12px;
    }

    .btn-close {
        background: #f1f5f9;
        border: 0;
        width: 32px;
        height: 32px;
        border-radius: 8px;
        cursor: pointer;
        font-weight: 700;
    }

    button:disabled {
        opacity: 0.55;
        cursor: not-allowed;
    }

    .heading-with-action {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 10px;
        flex-wrap: wrap;
        margin: 18px 0 10px;
    }

        .heading-with-action .matches-heading {
            margin: 0;
        }

    .btn-export-img {
        background: #eff6ff;
        color: #0b4f6c;
        border: 1px solid #93c5fd;
        padding: 5px 11px;
        border-radius: 8px;
        cursor: pointer;
        font-weight: 700;
        font-size: 12px;
        white-space: nowrap;
    }

        .btn-export-img:hover:not(:disabled) {
            background: #dbeafe;
        }

        .btn-export-img.playoff {
            background: #fffbeb;
            color: #b45309;
            border-color: #fcd34d;
        }

            .btn-export-img.playoff:hover:not(:disabled) {
                background: #fef3c7;
            }

    .empty-box {
        padding: 24px;
        text-align: center;
        color: #64748b;
        border: 1px dashed #cbd5e1;
        border-radius: 10px;
        background: #f8fafc;
    }

    .empty-mini {
        padding: 14px;
        text-align: center;
        color: #64748b;
        font-size: 13px;
        background: #f8fafc;
        border: 1px dashed #cbd5e1;
        border-radius: 8px;
    }

    .pools-grid {
        display: grid;
        grid-template-columns: repeat(auto-fill, minmax(180px, 1fr));
        gap: 10px;
        margin-bottom: 16px;
    }

    .pool-card {
        border: 1px solid #e2e8f0;
        border-radius: 10px;
        padding: 10px 12px;
        background: #f8fafc;
    }

    .pool-title {
        margin-bottom: 6px;
        color: #0f172a;
    }

    .pool-teams {
        margin: 0;
        padding-left: 18px;
        font-size: 13px;
        display: grid;
        gap: 3px;
    }

    .matches-heading {
        margin: 18px 0 10px;
        font-size: 15px;
        color: #0f172a;
        display: flex;
        align-items: center;
        gap: 8px;
        flex-wrap: wrap;
    }

    .playoff-heading {
        color: #b45309;
    }

    .legend-chip {
        font-size: 11px;
        padding: 2px 8px;
        border-radius: 999px;
        font-weight: 700;
    }

        .legend-chip.win {
            background: #d1fae5;
            color: #047857;
            border: 1px solid #6ee7b7;
        }

        .legend-chip.lose {
            background: #f1f5f9;
            color: #64748b;
            border: 1px solid #cbd5e1;
        }

    .diagram-grid {
        display: grid;
        grid-template-columns: repeat(auto-fill, minmax(280px, 1fr));
        gap: 12px;
    }

    .diagram-card {
        border: 1px solid #e2e8f0;
        border-radius: 10px;
        padding: 10px;
        background: #fff;
    }

    .diagram-card-head {
        display: flex;
        justify-content: space-between;
        font-size: 13px;
        margin-bottom: 6px;
        color: #334155;
    }

    .cycle-svg {
        width: 100%;
        height: auto;
        background: #f8fafc;
        border-radius: 8px;
    }

    .cycle-score-pill {
        fill: #ffffff;
        stroke: #94a3b8;
        stroke-width: 1.2;
        filter: drop-shadow(0 1px 2px rgba(15, 23, 42, 0.12));
    }

    .cycle-score-inline {
        font-size: 11px;
        font-weight: 800;
        paint-order: stroke;
        stroke: #ffffff;
        stroke-width: 2.5px;
        stroke-linejoin: round;
    }

    .cycle-node-idx {
        font-size: 11px;
        fill: #ffffff;
        font-weight: 800;
    }

    .cycle-node-label {
        font-size: 12px;
        font-weight: 800;
        paint-order: stroke;
        stroke: #f8fafc;
        stroke-width: 3px;
        stroke-linejoin: round;
    }

    .standings-mini {
        margin-top: 8px;
        display: grid;
        gap: 4px;
        font-size: 12px;
    }

    .standing-row {
        display: flex;
        justify-content: space-between;
        padding: 4px 8px;
        background: #f1f5f9;
        border-radius: 6px;
    }

    .matches-list {
        display: grid;
        gap: 6px;
        max-height: 280px;
        overflow-y: auto;
    }

    .match-item {
        display: flex;
        align-items: center;
        gap: 8px;
        flex-wrap: wrap;
        padding: 8px 10px;
        border: 1px solid #e2e8f0;
        border-radius: 8px;
        background: #f8fafc;
        font-size: 13px;
    }

        .match-item.playoff-item {
            background: #fffbeb;
            border-color: #fde68a;
        }

            .match-item.playoff-item.is-decided {
                background: #f0fdf4;
                border-color: #86efac;
            }

    .match-num {
        font-weight: 700;
        color: #475569;
        min-width: 68px;
    }

    .match-pool-tag {
        background: #e0e7ff;
        color: #3730a3;
        padding: 2px 7px;
        border-radius: 6px;
        font-size: 12px;
        font-weight: 600;
    }

    .match-pair {
        flex: 1;
        min-width: 180px;
    }

    .name-win {
        color: #047857;
        background: #d1fae5;
        padding: 1px 6px;
        border-radius: 5px;
    }

    .name-lose {
        color: #64748b;
        text-decoration: line-through;
        text-decoration-color: #cbd5e1;
    }

    .match-score-pill {
        background: #dbeafe;
        color: #0b4f6c;
        padding: 2px 8px;
        border-radius: 999px;
        font-size: 12px;
        font-weight: 700;
    }

    .match-winner-pill {
        background: #dcfce7;
        color: #166534;
        padding: 2px 8px;
        border-radius: 999px;
        font-size: 12px;
        font-weight: 700;
    }

    .match-pending-pill {
        background: #f1f5f9;
        color: #64748b;
        padding: 2px 8px;
        border-radius: 999px;
        font-size: 12px;
    }

    .vs {
        font-style: normal;
        color: #94a3b8;
        margin: 0 4px;
    }

    .bracket-scroll {
        overflow-x: auto;
        border: 1px solid #e2e8f0;
        border-radius: 10px;
        background: #f8fafc;
        padding: 8px;
    }

    .bracket-line {
        stroke: #94a3b8;
        stroke-width: 2;
    }

        .bracket-line.is-decided {
            stroke: #10b981;
            stroke-width: 2.3;
        }

    .slot-rect {
        fill: #fff;
        stroke: #94a3b8;
        stroke-width: 1.5;
    }

        .slot-rect.is-seed {
            fill: #fef3c7;
            stroke: #b45309;
        }

        .slot-rect.is-winner {
            fill: #ecfdf5;
            stroke: #059669;
            stroke-width: 2;
        }

    .slot-text {
        font-size: 12px;
        fill: #0f172a;
        font-weight: 600;
    }

        .slot-text.is-winner {
            fill: #047857;
            font-weight: 800;
        }

    .match-rect {
        fill: #fff;
        stroke: #0b4f6c;
        stroke-width: 1.5;
    }

        .match-rect.is-decided {
            fill: #f0fdf4;
            stroke: #059669;
            stroke-width: 2;
        }

        .match-rect.is-final {
            fill: #fffbeb;
            stroke: #b45309;
            stroke-width: 2.2;
        }

    .match-rect-title {
        font-size: 11px;
        fill: #475569;
        font-weight: 700;
    }

    .match-rect-pair {
        font-size: 12px;
        font-weight: 700;
    }

    .team-win {
        fill: #047857;
        font-weight: 800;
    }

    .team-lose {
        fill: #94a3b8;
        font-weight: 500;
    }

    .team-neutral {
        fill: #0f172a;
        font-weight: 700;
    }

    .vs-svg {
        fill: #64748b;
        font-weight: 500;
    }

    .crown-rect {
        fill: #fef9c3;
        stroke: #b45309;
        stroke-width: 2;
    }

        .crown-rect.has-champion {
            fill: #dcfce7;
            stroke: #059669;
            stroke-width: 2.5;
        }

    .crown-text {
        font-size: 13px;
        fill: #854d0e;
        font-weight: 800;
    }

    .crown-rect.has-champion + .crown-text {
        fill: #047857;
    }

    /* ==================== 升級後的 Modal 樣式 ==================== */
    .modal-backdrop {
        position: fixed;
        inset: 0;
        background: rgba(15, 23, 42, 0.58);
        display: flex;
        align-items: center;
        justify-content: center;
        padding: 16px;
        z-index: 50;
    }

    .modal-card {
        width: min(1040px, 100%);
        max-height: 90vh;
        overflow-y: auto;
        background: #fff;
        border-radius: 16px;
        padding: 22px;
        box-shadow: 0 24px 60px rgba(15, 23, 42, 0.28);
    }

    .modal-head {
        display: flex;
        justify-content: space-between;
        align-items: flex-start;
        gap: 12px;
        margin-bottom: 14px;
    }

        .modal-head h3 {
            margin: 0;
            font-size: 20px;
        }

    .modal-subtitle {
        margin: 4px 0 0;
        font-size: 13px;
        color: #64748b;
    }

    .modal-head-actions {
        display: flex;
        gap: 8px;
        align-items: center;
    }

    .modal-kpi-grid {
        display: grid;
        grid-template-columns: repeat(4, 1fr);
        gap: 10px;
        margin-bottom: 14px;
    }

    @media (max-width: 780px) {
        .modal-kpi-grid {
            grid-template-columns: repeat(2, 1fr);
        }
    }

    .kpi-card {
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        border-radius: 12px;
        padding: 12px 14px;
        display: flex;
        flex-direction: column;
        gap: 2px;
    }

    .kpi-label {
        font-size: 12px;
        color: #64748b;
        font-weight: 600;
    }

    .kpi-value {
        font-size: 20px;
        color: #0f172a;
    }

    .kpi-sub {
        font-size: 11px;
        color: #64748b;
    }

    .text-ok {
        color: #047857;
    }

    .text-warn {
        color: #b91c1c;
    }

    .modal-feedback {
        padding: 9px 14px;
        border-radius: 10px;
        margin-bottom: 12px;
        font-size: 13px;
        font-weight: 600;
    }

        .modal-feedback.success {
            background: #dcfce7;
            color: #166534;
            border: 1px solid #86efac;
        }

        .modal-feedback.error {
            background: #fee2e2;
            color: #991b1b;
            border: 1px solid #fca5a5;
        }

    .modal-step-bar {
        display: flex;
        align-items: center;
        gap: 10px;
        flex-wrap: wrap;
        margin-bottom: 10px;
    }

    .step-badge {
        background: #e2e8f0;
        color: #334155;
        font-size: 12px;
        font-weight: 700;
        padding: 4px 10px;
        border-radius: 999px;
    }

    .modal-cat-tabs {
        display: flex;
        gap: 6px;
        flex-wrap: wrap;
    }

    .mini-tab {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        padding: 6px 12px;
        border-radius: 999px;
        border: 1px solid #cbd5e1;
        background: #fff;
        cursor: pointer;
        font-size: 13px;
        font-weight: 600;
    }

        .mini-tab.active {
            background: #0b4f6c;
            color: #fff;
            border-color: #0b4f6c;
        }

    .tab-count {
        font-size: 11px;
        opacity: 0.85;
    }

    .modal-mode-tabs {
        display: grid;
        grid-template-columns: repeat(3, 1fr);
        gap: 8px;
        background: #f1f5f9;
        padding: 6px;
        border-radius: 12px;
        margin-bottom: 14px;
    }

    .mode-tab {
        display: inline-flex;
        align-items: center;
        justify-content: center;
        gap: 6px;
        padding: 9px 12px;
        border-radius: 8px;
        border: 0;
        background: transparent;
        color: #475569;
        font-weight: 700;
        font-size: 13px;
        cursor: pointer;
    }

        .mode-tab.active {
            background: #fff;
            color: #0f172a;
            box-shadow: 0 1px 3px rgba(15, 23, 42, 0.12);
        }

    .tab-alert {
        background: #fee2e2;
        color: #991b1b;
        padding: 1px 7px;
        border-radius: 999px;
        font-size: 11px;
    }

    .modal-tab-panel {
        display: grid;
        gap: 12px;
    }

    .rule-banner {
        background: #eff6ff;
        border: 1px solid #bfdbfe;
        color: #1e3a8a;
        padding: 9px 13px;
        border-radius: 10px;
        font-size: 13px;
    }

    .pair-columns {
        display: grid;
        grid-template-columns: 1.25fr 1fr;
        gap: 14px;
    }

    @media (max-width: 860px) {
        .pair-columns {
            grid-template-columns: 1fr;
        }
    }

    .pair-col {
        border: 1px solid #e2e8f0;
        border-radius: 12px;
        padding: 12px;
        background: #f8fafc;
        display: grid;
        gap: 8px;
        align-content: start;
    }

    .pair-col-head {
        display: flex;
        justify-content: space-between;
        align-items: baseline;
        gap: 8px;
        border-bottom: 1px solid #e2e8f0;
        padding-bottom: 6px;
    }

        .pair-col-head h4 {
            margin: 0;
            font-size: 14px;
        }

    .col-hint {
        font-size: 11px;
        color: #64748b;
    }

    .pair-card {
        background: #fff;
        border: 1px solid #e2e8f0;
        border-radius: 10px;
        padding: 10px 12px;
        display: flex;
        flex-direction: column;
        gap: 8px;
    }

        .pair-card.paired {
            flex-direction: row;
            justify-content: space-between;
            align-items: center;
            border-color: #bbf7d0;
            background: #f0fdf4;
        }

    .pair-card-info {
        display: flex;
        align-items: center;
        gap: 6px;
        flex-wrap: wrap;
    }

    .pair-seq {
        font-size: 12px;
        color: #15803d;
        font-weight: 700;
    }

    .pair-name {
        font-size: 14px;
        color: #0f172a;
    }

    .gender-tag {
        font-size: 11px;
        padding: 2px 7px;
        border-radius: 999px;
        font-weight: 700;
    }

        .gender-tag.g-男 {
            background: #dbeafe;
            color: #1d4ed8;
        }

        .gender-tag.g-女 {
            background: #fce7f3;
            color: #be185d;
        }

        .gender-tag.g-unknown {
            background: #e2e8f0;
            color: #475569;
        }

    .code-tag {
        background: #fef3c7;
        color: #92400e;
        font-size: 11px;
        padding: 2px 7px;
        border-radius: 999px;
        font-weight: 600;
    }

    .pair-actions {
        display: flex;
        gap: 6px;
        align-items: center;
        flex-wrap: wrap;
    }

    .pair-select {
        min-width: 170px;
        flex: 1;
    }

    .add-layout {
        display: grid;
        gap: 12px;
    }

    .add-card {
        border: 1px solid #e2e8f0;
        border-radius: 12px;
        padding: 14px;
        background: #f8fafc;
        display: grid;
        gap: 10px;
    }

        .add-card h4 {
            margin: 0;
            font-size: 14px;
            color: #0f172a;
        }

    .chip-row {
        display: flex;
        gap: 6px;
        flex-wrap: wrap;
        max-height: 150px;
        overflow-y: auto;
    }

    .player-chip {
        display: inline-flex;
        align-items: center;
        gap: 5px;
        padding: 5px 11px;
        border-radius: 999px;
        border: 1px solid #cbd5e1;
        background: #fff;
        cursor: pointer;
        font-size: 12px;
        font-weight: 600;
    }

        .player-chip small {
            color: #64748b;
            font-weight: 500;
        }

        .player-chip.active {
            background: #0b4f6c;
            color: #fff;
            border-color: #0b4f6c;
        }

            .player-chip.active small {
                color: #e0f2fe;
            }

    .add-form-grid {
        display: grid;
        grid-template-columns: 2fr 1fr 1fr;
        gap: 10px;
    }

    @media (max-width: 640px) {
        .add-form-grid {
            grid-template-columns: 1fr;
        }
    }

    .cat-checks {
        display: flex;
        gap: 8px;
        flex-wrap: wrap;
    }

    .check-pill {
        display: inline-flex;
        align-items: center;
        gap: 5px;
        background: #fff;
        border: 1px solid #cbd5e1;
        padding: 5px 10px;
        border-radius: 8px;
        font-size: 12px;
        font-weight: 600;
        cursor: pointer;
    }

    .add-submit-row {
        display: flex;
        justify-content: flex-end;
    }

    .modal-summary-bar {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 10px;
        flex-wrap: wrap;
        font-size: 13px;
    }

    .summary-note {
        color: #475569;
        font-weight: 600;
    }

    .filter-controls {
        display: flex;
        gap: 8px;
    }

    .roster-table-wrap {
        overflow-x: auto;
        border: 1px solid #e2e8f0;
        border-radius: 12px;
    }

    .roster-table {
        width: 100%;
        border-collapse: collapse;
        font-size: 13px;
        background: #fff;
    }

        .roster-table th {
            background: #f8fafc;
            color: #334155;
            font-weight: 700;
            border-bottom: 1px solid #e2e8f0;
            padding: 10px;
            text-align: left;
        }

        .roster-table td {
            border-bottom: 1px solid #f1f5f9;
            padding: 9px 10px;
            text-align: left;
            vertical-align: middle;
        }

    .empty-td {
        text-align: center !important;
        color: #64748b;
        padding: 20px !important;
    }

    .cat-tag-list {
        display: flex;
        gap: 4px;
        flex-wrap: wrap;
    }

    .cat-mini-tag {
        background: #e0e7ff;
        color: #3730a3;
        padding: 2px 7px;
        border-radius: 6px;
        font-size: 11px;
        font-weight: 600;
    }

    .muted-text {
        color: #94a3b8;
        font-size: 12px;
    }
</style>