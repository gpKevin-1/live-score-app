<script setup>
import { ref, computed, onMounted, watch } from 'vue'
import { useRouter } from 'vue-router'
import ScheduleTimetableModal from '../components/ScheduleTimetableModal.vue'

const router = useRouter()
const hubUrl = import.meta.env.VITE_HUB_URL || 'http://localhost:5190/scoreHub'
const apiBaseUrl = hubUrl.replace(/\/scoreHub\/?$/i, '')

const STORAGE_DRAW_KEY = 'tournament_draw_groups_v1'
const DEFAULT_CATEGORIES = ['男子單打', '女子單打', '男子雙打', '女子雙打', '混合雙打']

const registeredEntries = ref([])
const matchHistory = ref([])
const isLoading = ref(false)
const isSavingDraw = ref(false)
const loadError = ref('')

const selectedCategory = ref('男子雙打')
const poolCount = ref(1)
const roundMode = ref('single')
const roundLabel = ref('預賽 / 小組賽')

const poolAdvanceMap = ref({})
const playoffSeedCount = ref(0)
const playoffPlacementMode = ref('random_draw') // 'random_draw' | 'by_rank'
const drawnSeedKeys = ref([])
const drawnSlotOrderKeys = ref([])

const drawConfigsByCategory = ref({})
const statusMessage = ref('')
const isTimetableOpen = ref(false)

const currentConfig = computed(() => {
      return drawConfigsByCategory.value[selectedCategory.value] || null
})

// 撈取 match_log 歷史紀錄，供預賽循環與複賽對戰、圖表顯示分數與存取紀錄
const fetchMatchHistory = async () => {
      try {
        const res = await fetch(`${apiBaseUrl}/api/matches/history`)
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

// 依組別、階段（'prelim' | 'playoff'）與對戰組合找出對應的完賽紀錄（最新一筆在前）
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

      const sortedStageCandidates = [...stageCandidates].sort(
        (x, y) => Number(y.recordId || 0) - Number(x.recordId || 0)
      )

      if (a && b) {
        const targetPair = [a, b].sort().join('__vs__')
        const exactPairMatch = sortedStageCandidates.find((rec) => {
          const recA = normalizeTeamKey(rec?.teamA)
          const recB = normalizeTeamKey(rec?.teamB)
          if (!recA || !recB) return false
          return [recA, recB].sort().join('__vs__') === targetPair
        })
        if (exactPairMatch) return exactPairMatch
      }

      // 若複賽籤位仍為占位字樣（如 A組第1名），且該組別複賽有完賽紀錄時，對應最新該場複賽紀錄
      if (stageMode === 'playoff' && Number(matchItem?.playoffNumber || 1) === 1) {
        const isPlaceholderA = !a || a.includes('組第') || a.includes('勝方') || a.includes('種子')
        const isPlaceholderB = !b || b.includes('組第') || b.includes('勝方') || b.includes('種子')
        if (isPlaceholderA && isPlaceholderB) {
          return sortedStageCandidates[0] || null
        }
      }

      return null
}

// 只看分數（不顯示局數）
const formatPointsOnly = (record, compact = false) => {
      if (!record) return ''
      const pA = Number(record.scoreA ?? 0)
      const pB = Number(record.scoreB ?? 0)
      return compact ? `${pA}:${pB}` : `${pA} : ${pB}`
}

// 依預賽完賽紀錄計算各組隊伍名次，供複賽籤位帶出實際出線隊伍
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
            pointsFor: 0,
            pointsAgainst: 0
          })
        })

        const poolMatches = allMatches.filter(m => m.poolId === poolId || m.poolName === poolName)
        poolMatches.forEach((m) => {
          const rec = findStageRecordForMatch(m, 'prelim')
          if (!rec) return
          const keyA = normalizeTeamKey(rec.teamA || m.teamA)
          const keyB = normalizeTeamKey(rec.teamB || m.teamB)
          const scoreA = Number(rec.scoreA ?? 0)
          const scoreB = Number(rec.scoreB ?? 0)

          if (stats.has(keyA)) {
            const sA = stats.get(keyA)
            sA.played += 1
            sA.pointsFor += scoreA
            sA.pointsAgainst += scoreB
            if (normalizeTeamKey(rec.winner) === keyA || scoreA > scoreB) {
              sA.wins += 1
            }
          }
          if (stats.has(keyB)) {
            const sB = stats.get(keyB)
            sB.played += 1
            sB.pointsFor += scoreB
            sB.pointsAgainst += scoreA
            if (normalizeTeamKey(rec.winner) === keyB || scoreB > scoreA) {
              sB.wins += 1
            }
          }
        })

        const ranked = Array.from(stats.values()).sort((x, y) => {
          if (y.wins !== x.wins) return y.wins - x.wins
          const diffX = x.pointsFor - x.pointsAgainst
          const diffY = y.pointsFor - y.pointsAgainst
          if (diffY !== diffX) return diffY - diffX
          return y.pointsFor - x.pointsFor
        })

        map[poolId] = {
          poolId,
          poolName,
          rankedTeams: ranked
        }
      })

      return map
})

const resolveActualTeamNameForSlot = (slot) => {
      if (!slot) return ''
      const standing = poolStandingsById.value[slot.poolId]
      const rankIdx = Math.max(0, (Number(slot.rank) || 1) - 1)
      const rankedEntry = standing?.rankedTeams?.[rankIdx]
      if (rankedEntry && rankedEntry.played > 0) {
        return rankedEntry.teamName
      }
      return slot.label
}

// 依兩隊名稱在預賽循環圖連線中找對應分數
const findEdgeScoreLabel = (poolId, poolName, teamA, teamB) => {
      const cfg = currentConfig.value
      const matches = Array.isArray(cfg?.matches) ? cfg.matches : []
      const matched = matches.find(m =>
        (m.poolId === poolId || m.poolName === poolName) &&
        (
          (normalizeTeamKey(m.teamA) === normalizeTeamKey(teamA) && normalizeTeamKey(m.teamB) === normalizeTeamKey(teamB)) ||
          (normalizeTeamKey(m.teamA) === normalizeTeamKey(teamB) && normalizeTeamKey(m.teamB) === normalizeTeamKey(teamA))
        )
      )
      const rec = findStageRecordForMatch(
        matched || { teamA, teamB, eventCategory: selectedCategory.value },
        'prelim'
      )
      return rec ? formatPointsOnly(rec, true) : ''
}

const saveLocalConfigs = (configsMap) => {
      try {
        localStorage.setItem(STORAGE_DRAW_KEY, JSON.stringify(configsMap))
      } catch (err) {
        console.warn('寫入本機抽籤設定失敗:', err)
      }
}

const loadSavedConfigs = () => {
      try {
        const raw = localStorage.getItem(STORAGE_DRAW_KEY)
        if (raw) {
          const parsed = JSON.parse(raw)
          if (parsed && typeof parsed === 'object') {
            drawConfigsByCategory.value = parsed
          }
        }
      } catch (err) {
        console.warn('讀取本機抽籤設定失敗:', err)
      }
}

const getPoolLabel = (index) => {
      const letters = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ'
      const code = letters[index] || `${index + 1}`
      return `${code} 組`
}

const getPoolShortCode = (poolName, index) => {
      const raw = String(poolName || '').replace(/\s*組$/, '').trim()
      if (raw) return raw
      const letters = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ'
      return letters[index] || `${index + 1}`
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
      const fromDb = registeredEntries.value
        .map(e => (e.eventCategory || '').trim())
        .filter(Boolean)
      const fromSaved = Object.keys(drawConfigsByCategory.value || {})
      return Array.from(new Set([...DEFAULT_CATEGORIES, ...fromDb, ...fromSaved]))
})

const entriesInCategory = computed(() => {
      return registeredEntries.value.filter(e => e.eventCategory === selectedCategory.value)
})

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
      return Array.from({ length: count }, (_, idx) => {
        const teamCount = totalTeams > 0
          ? Math.floor(totalTeams / count) + (idx < (totalTeams % count) ? 1 : 0)
          : 0
        return {
          poolId: `pool_${idx + 1}`,
          poolName: getPoolLabel(idx),
          teamCount
        }
      })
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

      const maxRank = Math.max(
        1,
        ...rawPools.map(p => Math.max(0, Number(activeAdvanceMap[p.poolId] ?? 1) || 0))
      )

      const list = []
      for (let rank = 1; rank <= maxRank; rank++) {
        rawPools.forEach((p, idx) => {
          const pid = p.poolId || `pool_${idx + 1}`
          const pname = p.poolName || getPoolLabel(idx)
          const limit = Math.max(0, Number(activeAdvanceMap[pid] ?? 1) || 0)
          if (rank <= limit) {
            list.push({
              key: `${pid}_rank_${rank}`,
              label: `${pname}第${rank}名`,
              poolId: pid,
              poolName: pname,
              rank
            })
          }
        })
      }
      return list
})

const totalAdvancingFromPools = computed(() => {
      return qualifierSlotOptions.value.length
})

const maxSelectableSeeds = computed(() => {
      return Math.max(0, totalAdvancingFromPools.value - 2)
})

const resolveSeedAndChallengerSlots = (
      optionsList,
      seedCountVal,
      savedSeedKeys = [],
      savedChallengerOrderKeys = [],
      mode = playoffPlacementMode.value
) => {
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
            const remainingPool = shuffleArray(allKeys.filter(k => !validSaved.includes(k)))
            chosenSeedKeys = [...validSaved, ...remainingPool.slice(0, safeSeedCount - validSaved.length)]
          }
        } else {
          chosenSeedKeys = allKeys.slice(0, safeSeedCount)
        }
      }

      const seedSet = new Set(chosenSeedKeys)
      const seedSlots = chosenSeedKeys.map((k, idx) => ({
        ...optionByKey.get(k),
        isSeed: true,
        seedNumber: idx + 1,
        branchIndex: idx + 1,
        branchName: `★ 種子 ${idx + 1}`,
        label: optionByKey.get(k).label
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
        if (remByKey.size > 0) {
          orderedChallengers.push(...shuffleArray(Array.from(remByKey.values())))
        }
      } else {
        orderedChallengers = [...remainingOptions]
      }

      const challengerBranchIndex = seedSlots.length + 1
      const challengerSlots = orderedChallengers.map((item) => ({
        ...item,
        isSeed: false,
        seedNumber: null,
        branchIndex: challengerBranchIndex,
        branchName: '晉級籤位',
        label: item.label
      }))

      return {
        chosenSeedKeys,
        orderedChallengerKeys: challengerSlots.map(c => c.key),
        seedSlots,
        challengerSlots,
        branchCount: Math.max(1, seedSlots.length + (challengerSlots.length > 0 ? 1 : 0))
      }
}

watch([qualifierSlotOptions, playoffSeedCount, playoffPlacementMode], ([options, sCount, mode]) => {
      if (mode === 'random_draw') {
        const resolved = resolveSeedAndChallengerSlots(
          options,
          sCount,
          drawnSeedKeys.value,
          drawnSlotOrderKeys.value,
          'random_draw'
        )
        drawnSeedKeys.value = resolved.chosenSeedKeys
        drawnSlotOrderKeys.value = resolved.orderedChallengerKeys
      }
}, { immediate: true })

const buildPlayoffConfigPayload = (
      seedKeysVal = drawnSeedKeys.value,
      challengerKeysVal = drawnSlotOrderKeys.value
) => {
      const seeds = Math.max(0, Math.min(maxSelectableSeeds.value, Number(playoffSeedCount.value) || 0))
      const resolved = resolveSeedAndChallengerSlots(
        qualifierSlotOptions.value,
        seeds,
        seedKeysVal,
        challengerKeysVal,
        playoffPlacementMode.value
      )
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
        const savedAdvance = cfg.playoffConfig?.poolAdvanceMap || {}
        poolAdvanceMap.value = ensurePoolAdvanceDefaults(pCount, savedAdvance)
        playoffSeedCount.value = Math.max(0, Number(cfg.playoffConfig?.seedCount ?? 0) || 0)
        playoffPlacementMode.value = cfg.playoffConfig?.placementMode || 'random_draw'
        drawnSeedKeys.value = Array.isArray(cfg.playoffConfig?.drawnSeedKeys)
          ? [...cfg.playoffConfig.drawnSeedKeys]
          : []
        drawnSlotOrderKeys.value = Array.isArray(cfg.playoffConfig?.drawnSlotOrderKeys)
          ? [...cfg.playoffConfig.drawnSlotOrderKeys]
          : []
      } else {
        poolAdvanceMap.value = ensurePoolAdvanceDefaults(poolCount.value, poolAdvanceMap.value)
      }
}

const setAllPoolsAdvanceTo = (n) => {
      const safe = Math.max(0, Number(n) || 0)
      const next = {}
      for (const p of previewPools.value) {
        next[p.poolId] = safe
      }
      poolAdvanceMap.value = { ...poolAdvanceMap.value, ...next }
}

const buildPolygonCycleGeometry = (teamNames, poolId = '', poolName = '') => {
      const n = teamNames.length
      const cx = 180
      const cy = 140
      const r = 68

      if (n <= 0) return { nodes: [], edges: [], cx, cy }

      if (n === 1) {
        return {
          cx,
          cy,
          nodes: [{
            index: 0,
            name: teamNames[0],
            x: cx,
            y: cy - r,
            labelX: cx,
            labelY: cy - r - 18,
            anchor: 'middle'
          }],
          edges: []
        }
      }

      if (n === 2) {
        const p1 = { x: cx - 68, y: cy }
        const p2 = { x: cx + 68, y: cy }
        const midX = (p1.x + p2.x) / 2
        const midY = (p1.y + p2.y) / 2 - 12
        return {
          cx,
          cy,
          nodes: [
            { index: 0, name: teamNames[0], x: p1.x, y: p1.y, labelX: p1.x, labelY: p1.y - 20, anchor: 'middle' },
            { index: 1, name: teamNames[1], x: p2.x, y: p2.y, labelX: p2.x, labelY: p2.y + 24, anchor: 'middle' }
          ],
          edges: [{
            from: 0,
            to: 1,
            x1: p1.x,
            y1: p1.y,
            x2: p2.x,
            y2: p2.y,
            midX,
            midY,
            scoreLabel: findEdgeScoreLabel(poolId, poolName, teamNames[0], teamNames[1])
          }]
        }
      }

      const nodes = teamNames.map((name, idx) => {
        const angle = -Math.PI / 2 + (2 * Math.PI * idx) / n
        const x = cx + r * Math.cos(angle)
        const y = cy + r * Math.sin(angle)
        const cosA = Math.cos(angle)
        const sinA = Math.sin(angle)

        let anchor = 'middle'
        if (cosA > 0.25) anchor = 'start'
        else if (cosA < -0.25) anchor = 'end'

        const offsetX = cosA * 12
        const offsetY = sinA < -0.7 ? -15 : (sinA > 0.7 ? 18 : 4)

        return {
          index: idx,
          name,
          x,
          y,
          labelX: x + offsetX,
          labelY: y + offsetY,
          anchor
        }
      })

      const edges = []
      for (let i = 0; i < n; i++) {
        for (let j = i + 1; j < n; j++) {
          const x1 = nodes[i].x
          const y1 = nodes[i].y
          const x2 = nodes[j].x
          const y2 = nodes[j].y
          const rawMidX = (x1 + x2) / 2
          const rawMidY = (y1 + y2) / 2
          const dx = rawMidX - cx
          const dy = rawMidY - cy
          const dist = Math.hypot(dx, dy) || 1
          const pushOut = dist < 18 ? 16 : 6
          const midX = rawMidX + (dx / dist) * pushOut
          const midY = rawMidY + (dy / dist) * pushOut

          edges.push({
            from: i,
            to: j,
            x1,
            y1,
            x2,
            y2,
            midX,
            midY,
            scoreLabel: findEdgeScoreLabel(poolId, poolName, teamNames[i], teamNames[j])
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
        const shortCode = getPoolShortCode(poolName, idx)
        const teams = Array.isArray(pool.teams) ? pool.teams : []
        const teamNames = teams.map(t => t.displayTeamName)
        const poolMatches = allMatches.filter(m => m.poolId === poolId || m.poolName === poolName)
        const geometry = buildPolygonCycleGeometry(teamNames, poolId, poolName)

        return {
          poolId,
          poolName,
          shortCode,
          advanceCount: cfg.playoffConfig?.poolAdvanceMap?.[poolId] ?? poolAdvanceMap.value[poolId] ?? 1,
          teamNames,
          poolMatches,
          geometry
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
      const resolved = resolveSeedAndChallengerSlots(
        optionsList,
        seedCountVal,
        savedSeedKeys,
        savedChallengerKeys,
        mode
      )

      const matches = []
      let playoffNo = 1
      const stamp = Date.now()

      const findSavedPlayoffRecord = (playoffNumber, teamA, teamB) => {
        const matchedConfigRow = Array.isArray(existingPlayoffMatches)
          ? existingPlayoffMatches.find(row => Number(row.playoffNumber) === Number(playoffNumber))
          : null
        const targetA = matchedConfigRow?.teamA || teamA
        const targetB = matchedConfigRow?.teamB || teamB
        return findStageRecordForMatch(
          { teamA: targetA, teamB: targetB, playoffNumber, eventCategory: category },
          'playoff'
        )
      }

      const leafItems = [
        ...resolved.seedSlots.map((sSlot, idx) => {
          const actualName = resolveActualTeamNameForSlot(sSlot)
          return {
            id: `leaf_seed_${idx}`,
            slotLabel: sSlot.label,
            actualTeamName: actualName,
            label: actualName && actualName !== sSlot.label
              ? `${actualName}（${sSlot.label}）`
              : sSlot.label,
            branchName: sSlot.branchName,
            branchIndex: sSlot.branchIndex,
            isSeed: true,
            sourceKind: 'seed_bye'
          }
        }),
        ...resolved.challengerSlots.map((cSlot, idx) => {
          const actualName = resolveActualTeamNameForSlot(cSlot)
          return {
            id: `leaf_ch_${idx}`,
            slotLabel: cSlot.label,
            actualTeamName: actualName,
            label: actualName && actualName !== cSlot.label
              ? `${actualName}（${cSlot.label}）`
              : cSlot.label,
            branchName: cSlot.branchName,
            branchIndex: cSlot.branchIndex,
            isSeed: false,
            sourceKind: 'challenger'
          }
        })
      ]

      const slotRowHeight = 72
      const topPad = 24
      const bottomPad = 24
      const slotBoxWidth = 186
      const slotBoxHeight = 48
      const matchBoxWidth = 182
      const matchBoxHeight = 74

      const placedSlots = leafItems.map((item, idx) => {
        const centerY = topPad + idx * slotRowHeight + slotBoxHeight / 2
        return {
          ...item,
          x: 16,
          y: centerY,
          width: slotBoxWidth,
          height: slotBoxHeight
        }
      })

      const svgHeight = Math.max(
        180,
        topPad + Math.max(1, placedSlots.length) * slotRowHeight + bottomPad
      )

      let seedNodes = placedSlots
        .filter(n => n.isSeed)
        .map(n => ({ ...n }))

      let challengerNodes = placedSlots
        .filter(n => !n.isSeed)
        .map(n => ({ ...n }))

      const matchCards = []
      const connectors = []

      const stopThreshold = seedNodes.length > 0 ? 1 : 2
      let challengerRoundIdx = 1
      let currentColIndex = 1

      while (challengerNodes.length > stopThreshold) {
        const nextChallengers = []
        const pairCount = Math.floor(challengerNodes.length / 2)
        const colX = 16 + slotBoxWidth + (currentColIndex - 1) * 236 + 48

        for (let i = 0; i < pairCount; i++) {
          const matchNumber = playoffNo++
          const playoffCode = `複賽${matchNumber}`
          const a = challengerNodes[i * 2]
          const b = challengerNodes[i * 2 + 1]
          const stageDesc = `挑戰組第${challengerRoundIdx}輪`
          const teamAName = a.actualTeamName || a.label
          const teamBName = b.actualTeamName || b.label

          matches.push({
            drawMatchId: `${category}_po_ch_${stamp}_${matchNumber}`,
            playoffNumber: matchNumber,
            poolId: 'playoff_challenger',
            poolName: playoffCode,
            eventCategory: category,
            stageType: 'playoff',
            playoffRoundNumber: challengerRoundIdx,
            stageCode: 'PLAYOFF',
            roundCode: challengerRoundIdx,
            bracketCode: 'CHALLENGER',
            round: `${playoffCode} · ${stageDesc}`,
            teamA: teamAName,
            teamB: teamBName,
            teamAEntryId: null,
            teamBEntryId: null
          })

          const rec = findSavedPlayoffRecord(matchNumber, teamAName, teamBName)
          const displayA = rec?.teamA || teamAName
          const displayB = rec?.teamB || teamBName
          const centerY = (a.y + b.y) / 2
          const card = {
            id: `m_${matchNumber}`,
            matchNumber,
            label: playoffCode,
            matchupText: `${displayA} vs ${displayB}`,
            subLabel: rec ? `分數 ${formatPointsOnly(rec, true)} · 勝:${rec.winner}` : stageDesc,
            scoreLabel: rec ? formatPointsOnly(rec, true) : '',
            winnerLabel: rec?.winner || '',
            isFinal: false,
            x: colX,
            y: centerY,
            width: matchBoxWidth,
            height: matchBoxHeight
          }
          matchCards.push(card)

          connectors.push({
            id: `conn_${matchNumber}`,
            type: 'bracket_pair',
            fromTop: { x: a.x + a.width, y: a.y },
            fromBottom: { x: b.x + b.width, y: b.y },
            toBox: { x: card.x, y: card.y }
          })

          const winnerName = rec?.winner || `${playoffCode}勝方`
          nextChallengers.push({
            id: `ch_w_${matchNumber}`,
            slotLabel: `${playoffCode}勝方`,
            actualTeamName: rec?.winner || '',
            label: winnerName,
            branchIndex: resolved.branchCount,
            isSeed: false,
            x: card.x,
            y: card.y,
            width: card.width,
            height: card.height
          })
        }

        if (challengerNodes.length % 2 === 1) {
          nextChallengers.push(challengerNodes[challengerNodes.length - 1])
        }

        challengerNodes = nextChallengers
        challengerRoundIdx++
        currentColIndex++
      }

      const crossoverStartCol = currentColIndex
      let stagePool = [...seedNodes, ...challengerNodes]
      let crossoverRound = 1

      while (stagePool.length >= 2) {
        const nextStage = []
        const isFinalRound = stagePool.length === 2
        const roundNum = challengerRoundIdx + crossoverRound - 1
        const colIndex = crossoverStartCol + crossoverRound - 1
        const colX = 16 + slotBoxWidth + (colIndex - 1) * 236 + 48

        for (let i = 0; i + 1 < stagePool.length; i += 2) {
          const matchNumber = playoffNo++
          const playoffCode = `複賽${matchNumber}`
          const a = stagePool[i]
          const b = stagePool[i + 1]
          const stageDesc = isFinalRound
            ? '冠軍決賽'
            : (stagePool.length === 4 ? '準決賽' : `種子會師第${crossoverRound}輪`)
          const teamAName = a.actualTeamName || a.label
          const teamBName = b.actualTeamName || b.label

          matches.push({
            drawMatchId: `${category}_po_fin_${stamp}_${matchNumber}`,
            playoffNumber: matchNumber,
            poolId: 'playoff_final',
            poolName: playoffCode,
            eventCategory: category,
            stageType: 'playoff',
            playoffRoundNumber: roundNum,
            stageCode: 'PLAYOFF',
            roundCode: roundNum,
            bracketCode: isFinalRound ? 'FINAL' : `SEED_STAGE_${crossoverRound}`,
            round: `${playoffCode} · ${stageDesc}`,
            teamA: teamAName,
            teamB: teamBName,
            teamAEntryId: null,
            teamBEntryId: null
          })

          const rec = findSavedPlayoffRecord(matchNumber, teamAName, teamBName)
          const displayA = rec?.teamA || teamAName
          const displayB = rec?.teamB || teamBName
          const centerY = (a.y + b.y) / 2
          const card = {
            id: `m_${matchNumber}`,
            matchNumber,
            label: playoffCode,
            matchupText: `${displayA} vs ${displayB}`,
            subLabel: rec ? `分數 ${formatPointsOnly(rec, true)} · 勝:${rec.winner}` : stageDesc,
            scoreLabel: rec ? formatPointsOnly(rec, true) : '',
            winnerLabel: rec?.winner || '',
            isFinal: isFinalRound,
            x: colX,
            y: centerY,
            width: matchBoxWidth,
            height: matchBoxHeight
          }
          matchCards.push(card)

          connectors.push({
            id: `conn_${matchNumber}`,
            type: 'bracket_pair',
            fromTop: { x: a.x + a.width, y: a.y },
            fromBottom: { x: b.x + b.width, y: b.y },
            toBox: { x: card.x, y: card.y }
          })

          const winnerName = rec?.winner || (isFinalRound ? '冠軍' : `${playoffCode}勝方`)
          nextStage.push({
            id: `fin_w_${matchNumber}`,
            slotLabel: isFinalRound ? '冠軍' : `${playoffCode}勝方`,
            actualTeamName: rec?.winner || '',
            label: winnerName,
            branchIndex: a.branchIndex,
            isSeed: false,
            x: card.x,
            y: card.y,
            width: card.width,
            height: card.height
          })
        }

        if (stagePool.length % 2 === 1) {
          nextStage.push(stagePool[stagePool.length - 1])
        }

        if (isFinalRound) {
          stagePool = nextStage
          break
        }
        stagePool = nextStage
        crossoverRound++
      }

      const finalCard = matchCards.length > 0 ? matchCards[matchCards.length - 1] : null
      const crownBoxWidth = 108
      const crownBoxHeight = 68
      const crownX = (finalCard ? finalCard.x + finalCard.width + 44 : 16 + slotBoxWidth + 60)
      const crownY = finalCard ? finalCard.y : svgHeight / 2

      if (finalCard) {
        connectors.push({
          id: 'conn_crown',
          type: 'crown_line',
          fromX: finalCard.x + finalCard.width,
          fromY: finalCard.y,
          toX: crownX,
          toY: crownY
        })
      }

      const svgWidth = Math.max(700, crownX + crownBoxWidth + 28)

      const seedSummary = resolved.seedSlots.length > 0
        ? resolved.seedSlots.map(s => `${s.label}（獨立直通支線）`).join('、')
        : '無'

      return {
        matches,
        resolved,
        tree: {
          branchCount: resolved.branchCount,
          seedCount: resolved.seedSlots.length,
          seedSummary,
          placementModeLabel: mode === 'random_draw' ? '抽籤決定種子與位置' : '依分組名次',
          slotCount: resolved.seedSlots.length + resolved.challengerSlots.length,
          svgWidth,
          svgHeight,
          placedSlots,
          matchCards,
          connectors,
          crownBox: {
            x: crownX,
            y: crownY,
            width: crownBoxWidth,
            height: crownBoxHeight,
            championName: finalCard?.winnerLabel || '冠軍'
          }
        }
      }
}

const buildPairBracketPath = (conn) => {
      const startXTop = conn.fromTop.x
      const startYTop = conn.fromTop.y
      const startXBot = conn.fromBottom.x
      const startYBot = conn.fromBottom.y
      const endX = conn.toBox.x
      const endY = conn.toBox.y

      const maxStartX = Math.max(startXTop, startXBot)
      const spineX = Math.min(endX - 14, maxStartX + 22)

      return [
        `M ${startXTop} ${startYTop}`,
        `L ${spineX} ${startYTop}`,
        `L ${spineX} ${startYBot}`,
        `L ${startXBot} ${startYBot}`,
        `M ${spineX} ${endY}`,
        `L ${endX} ${endY}`
      ].join(' ')
}

const playoffTournamentTree = computed(() => {
      const cfg = currentConfig.value
      const seedCount = Math.max(0, Number(cfg?.playoffConfig?.seedCount ?? playoffSeedCount.value) || 0)
      const activeMode = cfg?.playoffConfig?.placementMode || playoffPlacementMode.value
      const activeSeedKeys = Array.isArray(cfg?.playoffConfig?.drawnSeedKeys) && cfg.playoffConfig.drawnSeedKeys.length > 0
        ? cfg.playoffConfig.drawnSeedKeys
        : drawnSeedKeys.value
      const activeChallengerKeys = Array.isArray(cfg?.playoffConfig?.drawnSlotOrderKeys) && cfg.playoffConfig.drawnSlotOrderKeys.length > 0
        ? cfg.playoffConfig.drawnSlotOrderKeys
        : drawnSlotOrderKeys.value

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
        console.error('撈取已報名名單失敗:', err)
        loadError.value = '無法載入已報名名單，請確認後端 API（/api/matches/registered-entries）是否已啟動。'
      } finally {
        isLoading.value = false
      }
}

const fetchDrawConfigsFromDb = async () => {
      try {
        const res = await fetch(`${apiBaseUrl}/api/matches/draw-configs`)
        if (!res.ok) throw new Error(`HTTP ${res.status}`)
        const dbMap = await res.json()
        if (dbMap && typeof dbMap === 'object' && Object.keys(dbMap).length > 0) {
          const merged = {}
          const allKeys = new Set([
            ...Object.keys(drawConfigsByCategory.value || {}),
            ...Object.keys(dbMap)
          ])
          for (const key of allKeys) {
            const localCfg = drawConfigsByCategory.value?.[key] || {}
            const remoteCfg = dbMap[key] || {}
            merged[key] = {
              ...localCfg,
              ...remoteCfg,
              matches: Array.isArray(remoteCfg.matches) && remoteCfg.matches.length > 0
                ? remoteCfg.matches
                : (localCfg.matches || []),
              playoffMatches: Array.isArray(remoteCfg.playoffMatches) && remoteCfg.playoffMatches.length > 0
                ? remoteCfg.playoffMatches
                : (localCfg.playoffMatches || []),
              playoffConfig: remoteCfg.playoffConfig || localCfg.playoffConfig || null
            }
          }
          drawConfigsByCategory.value = merged
          saveLocalConfigs(merged)
          syncFormWithCategory(selectedCategory.value)
        }
      } catch (err) {
        console.warn('從後端同步抽籤設定失敗，沿用本機快取:', err)
      }
}

const persistCategoryDrawToDb = async (categoryConfig) => {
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
        if (!res.ok) {
          const errBody = await res.text()
          throw new Error(errBody || `HTTP ${res.status}`)
        }
        const result = await res.json()

        if (Array.isArray(categoryConfig.playoffMatches) && categoryConfig.playoffMatches.length > 0) {
          const playoffRes = await fetch(`${apiBaseUrl}/api/matches/draw-configs`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({
              eventCategory: categoryConfig.eventCategory,
              poolCount: categoryConfig.poolCount,
              roundMode: categoryConfig.roundMode,
              roundLabel: '複賽',
              isPlayoff: true,
              playoffConfig: categoryConfig.playoffConfig || null,
              pools: [],
              matches: categoryConfig.playoffMatches
            })
          })
          if (!playoffRes.ok) {
            const errBody = await playoffRes.text()
            throw new Error(errBody || `複賽儲存失敗 HTTP ${playoffRes.status}`)
          }
        }

        return { ok: true, updatedAt: result.updatedAt || categoryConfig.updatedAt }
      } catch (err) {
        console.error('儲存抽籤設定到資料庫失敗:', err)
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
        if (!res.ok) {
          const errBody = await res.text()
          throw new Error(errBody || `HTTP ${res.status}`)
        }
        return { ok: true }
      } catch (err) {
        console.error('儲存複賽對戰到資料庫失敗:', err)
        return { ok: false, error: err.message }
      } finally {
        isSavingDraw.value = false
      }
}

const deleteCategoryDrawFromDb = async (categoryName) => {
      try {
        const encodedCat = encodeURIComponent(categoryName)
        const res = await fetch(`${apiBaseUrl}/api/matches/draw-configs?eventCategory=${encodedCat}`, {
          method: 'DELETE'
        })
        if (!res.ok) throw new Error(`HTTP ${res.status}`)
        return true
      } catch (err) {
        console.error('從資料庫刪除抽籤設定失敗:', err)
        return false
      }
}

const buildRoundRobinMatches = (pools, category, roundText, mode) => {
      const matches = []
      let seq = 1

      for (const pool of pools) {
        const poolCode = String(pool.poolId || `pool_${seq}`).trim()
        const bracketCode = poolCode.toUpperCase()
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
              bracketCode,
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
                bracketCode,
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

const runRandomDrawAndGenerate = async () => {
      const teams = entriesInCategory.value
      if (teams.length < 2) {
        alert(`「${selectedCategory.value}」目前報名隊伍不足 2 組，無法抽籤產生對戰。`)
        return
      }

      const validPoolCount = Math.max(1, Math.min(Number(poolCount.value) || 1, teams.length))
      poolCount.value = validPoolCount
      poolAdvanceMap.value = ensurePoolAdvanceDefaults(validPoolCount, poolAdvanceMap.value)

      const shuffled = shuffleArray(teams)
      const pools = Array.from({ length: validPoolCount }, (_, idx) => ({
        poolId: `pool_${idx + 1}`,
        poolName: getPoolLabel(idx),
        teams: []
      }))

      shuffled.forEach((team, index) => {
        const targetIdx = index % validPoolCount
        pools[targetIdx].teams.push(team)
      })

      const matches = buildRoundRobinMatches(
        pools,
        selectedCategory.value,
        roundLabel.value || '預賽 / 小組賽',
        roundMode.value
      )

      const safeSeeds = Math.max(0, Math.min(maxSelectableSeeds.value, Number(playoffSeedCount.value) || 0))
      const freshSeedKeys = playoffPlacementMode.value === 'random_draw'
        ? shuffleArray(qualifierSlotOptions.value.map(o => o.key)).slice(0, safeSeeds)
        : []
      const freshChallengerKeys = playoffPlacementMode.value === 'random_draw'
        ? shuffleArray(qualifierSlotOptions.value.map(o => o.key).filter(k => !freshSeedKeys.includes(k)))
        : []

      drawnSeedKeys.value = freshSeedKeys
      drawnSlotOrderKeys.value = freshChallengerKeys

      const playoffConfig = buildPlayoffConfigPayload(freshSeedKeys, freshChallengerKeys)
      const playoffMatches = buildPlayoffBracketAndMatches(
        selectedCategory.value,
        qualifierSlotOptions.value,
        safeSeeds,
        freshSeedKeys,
        freshChallengerKeys,
        playoffPlacementMode.value
      ).matches

      const newConfig = {
        eventCategory: selectedCategory.value,
        poolCount: validPoolCount,
        roundMode: roundMode.value,
        roundLabel: roundLabel.value || '預賽 / 小組賽',
        pools,
        matches,
        playoffConfig,
        playoffMatches,
        updatedAt: new Date().toLocaleString('zh-TW', { hour12: false })
      }

      drawConfigsByCategory.value = {
        ...drawConfigsByCategory.value,
        [selectedCategory.value]: newConfig
      }
      saveLocalConfigs(drawConfigsByCategory.value)

      const dbRes = await persistCategoryDrawToDb(newConfig)
      if (dbRes.ok) {
        if (dbRes.updatedAt) {
          drawConfigsByCategory.value[selectedCategory.value].updatedAt = dbRes.updatedAt
          saveLocalConfigs(drawConfigsByCategory.value)
        }
        statusMessage.value = `✅ 已完成「${selectedCategory.value}」${validPoolCount} 組抽籤（預賽 ${matches.length} 場、複賽 ${playoffMatches.length} 場）並已存入資料庫。`
      } else {
        statusMessage.value = `⚠️ 已完成「${selectedCategory.value}」抽籤並存於本機，但寫入資料庫失敗：${dbRes.error}`
      }
}

const generateOnlyPlayoffMatches = async (forceRedrawSlots = false) => {
      const cat = selectedCategory.value
      const existing = drawConfigsByCategory.value[cat] || {
        eventCategory: cat,
        poolCount: poolCount.value || 1,
        roundMode: roundMode.value || 'single',
        roundLabel: roundLabel.value || '預賽 / 小組賽',
        pools: [],
        matches: []
      }

      const safeSeeds = Math.max(0, Math.min(maxSelectableSeeds.value, Number(playoffSeedCount.value) || 0))
      let nextSeedKeys = [...drawnSeedKeys.value]
      let nextChallengerKeys = [...drawnSlotOrderKeys.value]

      if (playoffPlacementMode.value === 'random_draw') {
        if (forceRedrawSlots || nextSeedKeys.length !== safeSeeds) {
          const shuffledAll = shuffleArray(qualifierSlotOptions.value.map(o => o.key))
          nextSeedKeys = shuffledAll.slice(0, safeSeeds)
          nextChallengerKeys = shuffledAll.slice(safeSeeds)
        } else {
          nextChallengerKeys = shuffleArray(
            qualifierSlotOptions.value.map(o => o.key).filter(k => !nextSeedKeys.includes(k))
          )
        }
      } else {
        nextSeedKeys = []
        nextChallengerKeys = []
      }

      drawnSeedKeys.value = nextSeedKeys
      drawnSlotOrderKeys.value = nextChallengerKeys

      const playoffConfig = buildPlayoffConfigPayload(nextSeedKeys, nextChallengerKeys)
      const playoffMatches = buildPlayoffBracketAndMatches(
        cat,
        qualifierSlotOptions.value,
        safeSeeds,
        nextSeedKeys,
        nextChallengerKeys,
        playoffPlacementMode.value,
        existing.playoffMatches || []
      ).matches

      const updatedConfig = {
        ...existing,
        playoffConfig,
        playoffMatches,
        updatedAt: new Date().toLocaleString('zh-TW', { hour12: false })
      }

      drawConfigsByCategory.value = {
        ...drawConfigsByCategory.value,
        [cat]: updatedConfig
      }
      saveLocalConfigs(drawConfigsByCategory.value)

      const dbRes = await persistOnlyPlayoffToDb(cat, playoffMatches, updatedConfig)
      if (dbRes.ok) {
        statusMessage.value = forceRedrawSlots
          ? `🔀 已重新抽籤決定「${cat}」複賽種子與對戰位置（共 ${playoffMatches.length} 場），原預賽對戰已保留！`
          : `🏆 已更新「${cat}」複賽規則與對戰（共 ${playoffMatches.length} 場），原預賽對戰已保留！`
      } else {
        statusMessage.value = `⚠️ 已更新「${cat}」複賽對戰並存於本機，但寫入資料庫失敗：${dbRes.error}`
      }
}

const rebuildMatchesFromCurrentPools = async () => {
      const cfg = drawConfigsByCategory.value[selectedCategory.value]
      if (!cfg || !Array.isArray(cfg.pools)) return

      const matches = buildRoundRobinMatches(
        cfg.pools,
        selectedCategory.value,
        roundLabel.value || '預賽 / 小組賽',
        roundMode.value
      )

      const playoffConfig = buildPlayoffConfigPayload(drawnSeedKeys.value, drawnSlotOrderKeys.value)

      const updatedConfig = {
        ...cfg,
        roundMode: roundMode.value,
        roundLabel: roundLabel.value || '預賽 / 小組賽',
        playoffConfig,
        matches,
        updatedAt: new Date().toLocaleString('zh-TW', { hour12: false })
      }

      drawConfigsByCategory.value = {
        ...drawConfigsByCategory.value,
        [selectedCategory.value]: updatedConfig
      }
      saveLocalConfigs(drawConfigsByCategory.value)

      const dbRes = await persistCategoryDrawToDb(updatedConfig)
      if (dbRes.ok) {
        statusMessage.value = `🔄 已依目前分組重新產生「${selectedCategory.value}」循環對戰（共 ${matches.length} 場）並已同步至資料庫。`
      } else {
        statusMessage.value = `⚠️ 已重算「${selectedCategory.value}」循環對戰並存於本機，但同步資料庫失敗：${dbRes.error}`
      }
}

const clearCategoryDraw = async () => {
      const targetCat = selectedCategory.value
      if (!confirm(`確定要清除「${targetCat}」的抽籤與分組設定嗎？`)) return

      const next = { ...drawConfigsByCategory.value }
      delete next[targetCat]
      drawConfigsByCategory.value = next
      saveLocalConfigs(next)

      const deletedInDb = await deleteCategoryDrawFromDb(targetCat)
      if (deletedInDb) {
        statusMessage.value = `🗑️ 已清除「${targetCat}」抽籤設定（含資料庫紀錄）。`
      } else {
        statusMessage.value = `⚠️ 已清除本機「${targetCat}」抽籤設定，但刪除資料庫紀錄時發生錯誤。`
      }
}

const handleCategoryChange = (cat) => {
      selectedCategory.value = cat
      statusMessage.value = ''
      syncFormWithCategory(cat)
}

const goBackToManager = () => {
      router.push('/manager')
}

onMounted(async () => {
      poolAdvanceMap.value = ensurePoolAdvanceDefaults(poolCount.value)
      loadSavedConfigs()
      syncFormWithCategory(selectedCategory.value)
      await Promise.all([
        fetchDrawConfigsFromDb(),
        fetchRegisteredEntries(),
        fetchMatchHistory()
      ])
})
</script>

<template>
    <div class="draw-page">
        <header class="draw-header">
            <div>
                <h1>🎲 賽程分組、彈性晉級與複賽支線設定</h1>
                <p>從晉級名額中抽出種子直通（獨立支線），其餘晉級者先打淘汰賽，勝方再與種子會師</p>
            </div>
            <div class="header-actions">
                <button @click="isTimetableOpen = true" class="btn-timetable" type="button">
                    📅 產生賽程時間表（含複賽）
                </button>
                <button @click="fetchDrawConfigsFromDb(); fetchRegisteredEntries(); fetchMatchHistory()"
                        :disabled="isLoading || isSavingDraw"
                        class="btn-secondary"
                        type="button">
                    {{ isLoading ? '⏳ 讀取中...' : '🔄 重新載入名單與抽籤' }}
                </button>
                <button @click="goBackToManager" class="btn-primary" type="button">
                    ← 返回管理端（Manager）
                </button>
            </div>
        </header>

        <div v-if="statusMessage" class="status-banner">
            {{ statusMessage }}
        </div>

        <div v-if="loadError" class="error-banner">
            {{ loadError }}
        </div>

        <section class="category-bar">
            <button v-for="cat in categories"
                    :key="cat"
                    type="button"
                    class="cat-pill"
                    :class="{ active: selectedCategory === cat }"
                    @click="handleCategoryChange(cat)">
                <span>{{ cat }}</span>
                <span class="cat-badge">
                    {{ registeredEntries.filter(e => e.eventCategory === cat).length }} 隊
                </span>
                <span v-if="drawConfigsByCategory[cat]" class="drawn-dot" title="已抽籤">✓</span>
            </button>
        </section>

        <div class="draw-grid">
            <section class="panel">
                <h2>1. 「{{ selectedCategory }}」已報名名單（{{ entriesInCategory.length }} 隊）</h2>

                <div v-if="entriesInCategory.length === 0" class="empty-box">
                    此組別目前尚無已報名資料。
                </div>
                <div v-else class="entry-list">
                    <div v-for="(item, idx) in entriesInCategory" :key="item.entryId || idx" class="entry-item">
                        <span class="entry-index">#{{ idx + 1 }}</span>
                        <span class="entry-name">{{ item.displayTeamName }}</span>
                        <span v-if="item.skillLevel" class="entry-sub">{{ item.skillLevel }}</span>
                    </div>
                </div>

                <hr class="divider" />

                <h2>2. 預賽分組、各組晉級數與種子抽籤設定</h2>
                <div class="form-grid">
                    <div class="form-group">
                        <label for="pool-count">預賽分成幾組循環</label>
                        <input id="pool-count"
                               v-model.number="poolCount"
                               type="number"
                               min="1"
                               :max="Math.max(1, entriesInCategory.length)"
                               class="input" />
                    </div>

                    <div class="form-group">
                        <label for="round-mode">組內循環方式</label>
                        <select id="round-mode" v-model="roundMode" class="input">
                            <option value="single">單循環（每隊交手 1 次）</option>
                            <option value="double">雙循環（每隊主客交手 2 次）</option>
                        </select>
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
                                <span class="pool-adv-name">
                                    {{ p.poolName }}
                                    <small v-if="p.teamCount > 0">（{{ p.teamCount }} 隊循環）</small>
                                </span>
                                <input v-model.number="poolAdvanceMap[p.poolId]"
                                       type="number"
                                       min="0"
                                       :max="Math.max(1, p.teamCount || 8)"
                                       class="input advance-num-input" />
                            </div>
                        </div>
                    </div>

                    <div class="form-group">
                        <label for="playoff-seed-count">從晉級者中抽幾位當種子（直通）</label>
                        <input id="playoff-seed-count"
                               v-model.number="playoffSeedCount"
                               type="number"
                               min="0"
                               :max="maxSelectableSeeds"
                               class="input" />
                        <small class="hint">
                            {{
                playoffSeedCount > 0
                  ? `種子直通：${playoffTournamentTree.seedSummary}`
                  : `共 ${totalAdvancingFromPools} 人晉級，可抽 0～${maxSelectableSeeds} 位當種子`
                            }}
                        </small>
                    </div>

                    <div class="form-group">
                        <label for="playoff-placement-mode">複賽對戰決定方式</label>
                        <select id="playoff-placement-mode" v-model="playoffPlacementMode" class="input">
                            <option value="random_draw">抽的（隨機抽籤決定種子與位置）</option>
                            <option value="by_rank">排的（依分組名次固定排列）</option>
                        </select>
                        <small class="hint">被抽到種子的直接晉級，其餘先打淘汰賽</small>
                    </div>

                    <div class="form-group full-span">
                        <label for="round-label">預賽階段名稱</label>
                        <input id="round-label"
                               v-model="roundLabel"
                               type="text"
                               class="input"
                               placeholder="例如：預賽 / 小組賽" />
                    </div>
                </div>

                <div class="action-buttons">
                    <button @click="runRandomDrawAndGenerate"
                            :disabled="isSavingDraw"
                            class="btn-success"
                            type="button">
                        {{ isSavingDraw ? '💾 儲存至資料庫中...' : '🎲 一鍵抽籤：產生預賽循環 ＋ 複賽賽程' }}
                    </button>
                    <button v-if="playoffPlacementMode === 'random_draw'"
                            @click="generateOnlyPlayoffMatches(true)"
                            :disabled="isSavingDraw"
                            class="btn-redraw"
                            type="button">
                        🔀 重抽複賽種子與籤位位置
                    </button>
                    <button @click="generateOnlyPlayoffMatches(false)"
                            :disabled="isSavingDraw"
                            class="btn-playoff"
                            type="button">
                        🏆 儲存複賽規則與對戰
                    </button>
                    <button v-if="currentConfig?.matches?.length"
                            @click="rebuildMatchesFromCurrentPools"
                            :disabled="isSavingDraw"
                            class="btn-outline"
                            type="button">
                        🔁 依目前分組重算預賽
                    </button>
                    <button v-if="currentConfig"
                            @click="clearCategoryDraw"
                            :disabled="isSavingDraw"
                            class="btn-danger-outline"
                            type="button">
                        清除此組抽籤
                    </button>
                </div>
            </section>

            <section class="panel">
                <div class="panel-top">
                    <h2>3. 「{{ selectedCategory }}」預賽與複賽對戰預覽</h2>
                    <span v-if="currentConfig" class="meta-time">更新：{{ currentConfig.updatedAt }}</span>
                </div>

                <div v-if="!currentConfig" class="empty-box">
                    尚未針對「{{ selectedCategory }}」執行抽籤。請設定各組晉級數與種子數後點擊抽籤。
                </div>

                <template v-else>
                    <div v-if="currentConfig.pools?.length" class="pools-grid">
                        <div v-for="pool in currentConfig.pools" :key="pool.poolId" class="pool-card">
                            <div class="pool-title">
                                <strong>{{ pool.poolName }}</strong>
                                <span>{{ pool.teams.length }} 隊（取 {{ currentConfig.playoffConfig?.poolAdvanceMap?.[pool.poolId] ?? poolAdvanceMap[pool.poolId] ?? 1 }} 晉級）</span>
                            </div>
                            <ol class="pool-teams">
                                <li v-for="t in pool.teams" :key="t.entryId || t.displayTeamName">
                                    {{ t.displayTeamName }}
                                </li>
                            </ol>
                        </div>
                    </div>

                    <h3 class="matches-heading">
                        預賽循環對戰（共 {{ currentConfig.matches?.length || 0 }} 場）
                    </h3>
                    <div class="matches-list">
                        <div v-for="(m, idx) in (currentConfig.matches || [])" :key="m.drawMatchId" class="match-item">
                            <span class="match-num">第 {{ idx + 1 }} 場</span>
                            <span class="match-pool-tag">{{ m.poolName }}</span>
                            <span class="match-pair">
                                <strong>{{ m.teamA }}</strong>
                                <em class="vs">VS</em>
                                <strong>{{ m.teamB }}</strong>
                            </span>

                            <template v-if="findStageRecordForMatch(m, 'prelim')">
                                <span class="points-pill">
                                    分數：{{ formatPointsOnly(findStageRecordForMatch(m, 'prelim')) }}
                                </span>
                                <span class="winner-pill">
                                    勝：{{ findStageRecordForMatch(m, 'prelim').winner }}
                                </span>
                                <span class="record-time-pill">
                                    存檔：{{ findStageRecordForMatch(m, 'prelim').savedAt }}
                                </span>
                            </template>
                            <span v-else class="unrecorded-pill">尚未存檔</span>
                        </div>
                    </div>

                    <div v-if="prelimDiagramPools.length > 0" class="inline-diagram-block">
                        <h3 class="matches-heading">🔺 「{{ selectedCategory }}」預賽循環圖（含分數）</h3>
                        <div class="poly-grid">
                            <div v-for="pool in prelimDiagramPools" :key="pool.poolId" class="poly-card">
                                <div class="poly-card-top">
                                    <strong>{{ pool.poolName }}</strong>
                                    <span>{{ pool.teamNames.length }} 隊 · 取 {{ pool.advanceCount }} 晉級</span>
                                </div>
                                <svg viewBox="0 0 360 280" class="poly-svg" role="img" :aria-label="`${pool.poolName}循環圖`">
                                    <line v-for="(edge, eIdx) in pool.geometry.edges"
                                          :key="eIdx"
                                          :x1="edge.x1"
                                          :y1="edge.y1"
                                          :x2="edge.x2"
                                          :y2="edge.y2"
                                          class="poly-edge" />
                                    <text :x="pool.geometry.cx"
                                          :y="pool.geometry.cy + 6"
                                          text-anchor="middle"
                                          class="poly-center-label">
                                        {{ pool.shortCode }}
                                    </text>
                                    <g v-for="edge in pool.geometry.edges" :key="`score_${edge.from}_${edge.to}`">
                                        <template v-if="edge.scoreLabel">
                                            <rect :x="edge.midX - 24"
                                                  :y="edge.midY - 8"
                                                  width="48"
                                                  height="15"
                                                  rx="4"
                                                  class="poly-score-bg" />
                                            <text :x="edge.midX"
                                                  :y="edge.midY + 3"
                                                  text-anchor="middle"
                                                  class="poly-score-text">
                                                {{ edge.scoreLabel }}
                                            </text>
                                        </template>
                                    </g>
                                    <g v-for="node in pool.geometry.nodes" :key="node.index">
                                        <circle :cx="node.x" :cy="node.y" r="5.5" class="poly-dot" />
                                        <text :x="node.labelX"
                                              :y="node.labelY"
                                              :text-anchor="node.anchor"
                                              class="poly-team-text">
                                            {{ node.name }}
                                        </text>
                                    </g>
                                </svg>
                            </div>
                        </div>
                    </div>

                    <h3 class="matches-heading playoff-heading">
                        複賽對戰安排（{{ playoffTournamentTree.placementModeLabel }} · 種子：{{ playoffTournamentTree.seedSummary }}，共 {{ currentConfig.playoffMatches?.length || 0 }} 場）
                    </h3>
                    <div v-if="!currentConfig.playoffMatches?.length" class="empty-box small-empty">
                        尚未產生複賽對戰，可點擊左側「🏆 儲存複賽規則與對戰」或「🎲 一鍵抽籤」。
                    </div>
                    <div v-else class="matches-list">
                        <div v-for="(pm, pIdx) in currentConfig.playoffMatches" :key="pm.drawMatchId" class="match-item playoff-item">
                            <span class="match-num">複賽{{ pm.playoffNumber || (pIdx + 1) }}</span>
                            <span class="match-playoff-tag">{{ pm.round }}</span>
                            <span class="match-pair">
                                <strong>{{ pm.teamA }}</strong>
                                <em class="vs">VS</em>
                                <strong>{{ pm.teamB }}</strong>
                            </span>

                            <template v-if="findStageRecordForMatch(pm, 'playoff')">
                                <span class="points-pill">
                                    分數：{{ formatPointsOnly(findStageRecordForMatch(pm, 'playoff')) }}
                                </span>
                                <span class="winner-pill">
                                    勝：{{ findStageRecordForMatch(pm, 'playoff').winner }}
                                </span>
                                <span class="record-time-pill">
                                    存檔：{{ findStageRecordForMatch(pm, 'playoff').savedAt }}
                                </span>
                            </template>
                            <span v-else class="unrecorded-pill">尚未存檔</span>
                        </div>
                    </div>

                    <div class="inline-diagram-block">
                        <h3 class="matches-heading playoff-heading">
                            👑 「{{ selectedCategory }}」複賽支線淘汰圖（{{ playoffTournamentTree.placementModeLabel }} · 種子：{{ playoffTournamentTree.seedSummary }}）
                        </h3>

                        <div v-if="playoffTournamentTree.slotCount < 2" class="empty-box small-empty">
                            目前晉級籤位不足 2 隊，無法形成複賽對戰。
                        </div>

                        <div v-else class="tree-scroll-wrap">
                            <div class="coord-canvas"
                                 :style="{
                     width: `${playoffTournamentTree.svgWidth}px`,
                     height: `${playoffTournamentTree.svgHeight}px`
                   }">
                                <svg class="coord-svg"
                                     :width="playoffTournamentTree.svgWidth"
                                     :height="playoffTournamentTree.svgHeight"
                                     :viewBox="`0 0 ${playoffTournamentTree.svgWidth} ${playoffTournamentTree.svgHeight}`">
                                    <template v-for="conn in playoffTournamentTree.connectors" :key="conn.id">
                                        <path v-if="conn.type === 'bracket_pair'"
                                              :d="buildPairBracketPath(conn)"
                                              class="bracket-line"
                                              fill="none" />
                                        <line v-else-if="conn.type === 'crown_line'"
                                              :x1="conn.fromX"
                                              :y1="conn.fromY"
                                              :x2="conn.toX"
                                              :y2="conn.toY"
                                              class="bracket-line" />
                                    </template>
                                </svg>

                                <div v-for="slot in playoffTournamentTree.placedSlots"
                                     :key="slot.id"
                                     class="coord-slot-box"
                                     :class="{ 'is-seed': slot.isSeed }"
                                     :style="{
                       left: `${slot.x}px`,
                       top: `${slot.y - slot.height / 2}px`,
                       width: `${slot.width}px`,
                       height: `${slot.height}px`
                     }">
                                    <span class="slot-branch-pill">{{ slot.branchName }}</span>
                                    <span class="slot-name">{{ slot.label }}</span>
                                </div>

                                <div v-for="slot in playoffTournamentTree.placedSlots.filter(s => s.isSeed)"
                                     :key="`bye_lbl_${slot.id}`"
                                     class="coord-bye-tag"
                                     :style="{
                       left: `${slot.x + slot.width + 10}px`,
                       top: `${slot.y}px`
                     }">
                                    直接晉級
                                </div>

                                <div v-for="card in playoffTournamentTree.matchCards"
                                     :key="card.id"
                                     class="coord-match-box"
                                     :class="{ 'is-final-box': card.isFinal, 'has-score': Boolean(card.scoreLabel) }"
                                     :style="{
                       left: `${card.x}px`,
                       top: `${card.y - card.height / 2}px`,
                       width: `${card.width}px`,
                       height: `${card.height}px`
                     }">
                                    <div class="round-match-title">{{ card.label }}</div>
                                    <div class="round-match-matchup" :title="card.matchupText">{{ card.matchupText }}</div>
                                    <div class="round-match-sub">{{ card.subLabel }}</div>
                                </div>

                                <div class="coord-crown-box"
                                     :style="{
                       left: `${playoffTournamentTree.crownBox.x}px`,
                       top: `${playoffTournamentTree.crownBox.y - playoffTournamentTree.crownBox.height / 2}px`,
                       width: `${playoffTournamentTree.crownBox.width}px`,
                       height: `${playoffTournamentTree.crownBox.height}px`
                     }">
                                    <div class="crown-symbol">👑</div>
                                    <div class="crown-label">{{ playoffTournamentTree.crownBox.championName }}</div>
                                </div>
                            </div>
                        </div>
                    </div>
                </template>
            </section>
        </div>

        <ScheduleTimetableModal :open="isTimetableOpen"
                                :draw-configs="drawConfigsByCategory"
                                :match-history="matchHistory"
                                :default-court-count="4"
                                :allow-dispatch="false"
                                @close="isTimetableOpen = false" />
    </div>
</template>

<style scoped>
    .points-pill {
        background: #e0f2fe;
        color: #0369a1;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 11.5px;
        font-weight: bold;
        font-family: monospace;
    }

    .winner-pill {
        background: #fef3c7;
        color: #b45309;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 11.5px;
        font-weight: bold;
    }

    .record-time-pill {
        background: #f1f5f9;
        color: #475569;
        padding: 2px 7px;
        border-radius: 6px;
        font-size: 11px;
        font-family: monospace;
    }

    .unrecorded-pill {
        background: #f8fafc;
        color: #94a3b8;
        border: 1px dashed #cbd5e1;
        padding: 2px 7px;
        border-radius: 6px;
        font-size: 11px;
    }

    .draw-page {
        max-width: 1280px;
        margin: 20px auto;
        padding: 24px;
        background: #f1f5f9;
        border-radius: 16px;
        font-family: sans-serif;
        color: #0f172a;
    }

    .draw-header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 12px;
        background: #ffffff;
        padding: 18px 22px;
        border-radius: 12px;
        margin-bottom: 16px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
    }

        .draw-header h1 {
            margin: 0 0 4px 0;
            font-size: 22px;
        }

        .draw-header p {
            margin: 0;
            font-size: 13px;
            color: #64748b;
        }

    .header-actions {
        display: flex;
        gap: 10px;
        flex-wrap: wrap;
    }

    .btn-timetable {
        background: #0f766e;
        color: #ffffff;
        border: none;
        padding: 9px 14px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

        .btn-timetable:hover {
            background: #0d9488;
        }

    .status-banner {
        background: #dcfce7;
        color: #166534;
        border: 1px solid #86efac;
        padding: 10px 16px;
        border-radius: 8px;
        margin-bottom: 14px;
        font-size: 14px;
        font-weight: bold;
    }

    .error-banner {
        background: #fef2f2;
        color: #b91c1c;
        border: 1px solid #fecaca;
        padding: 10px 16px;
        border-radius: 8px;
        margin-bottom: 14px;
        font-size: 14px;
    }

    .category-bar {
        display: flex;
        flex-wrap: wrap;
        gap: 8px;
        margin-bottom: 18px;
    }

    .cat-pill {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        padding: 8px 14px;
        border-radius: 999px;
        border: 1px solid #cbd5e1;
        background: #ffffff;
        color: #334155;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

        .cat-pill.active {
            background: #2563eb;
            color: #ffffff;
            border-color: #2563eb;
        }

    .cat-badge {
        background: rgba(15, 23, 42, 0.08);
        padding: 2px 7px;
        border-radius: 999px;
        font-size: 11px;
    }

    .cat-pill.active .cat-badge {
        background: rgba(255, 255, 255, 0.25);
    }

    .drawn-dot {
        background: #16a34a;
        color: #ffffff;
        border-radius: 50%;
        width: 16px;
        height: 16px;
        font-size: 11px;
        display: inline-flex;
        align-items: center;
        justify-content: center;
    }

    .draw-grid {
        display: grid;
        grid-template-columns: 1fr 1.35fr;
        gap: 20px;
    }

    .panel {
        background: #ffffff;
        padding: 20px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
    }

        .panel h2 {
            margin: 0 0 12px 0;
            font-size: 17px;
        }

    .panel-top {
        display: flex;
        justify-content: space-between;
        align-items: baseline;
        gap: 8px;
        margin-bottom: 12px;
    }

    .meta-time {
        font-size: 12px;
        color: #64748b;
    }

    .empty-box {
        background: #f8fafc;
        border: 1px dashed #cbd5e1;
        border-radius: 8px;
        padding: 24px;
        text-align: center;
        color: #64748b;
        font-size: 14px;
    }

    .small-empty {
        padding: 14px;
        font-size: 13px;
    }

    .entry-list {
        display: flex;
        flex-direction: column;
        gap: 6px;
        max-height: 190px;
        overflow-y: auto;
    }

    .entry-item {
        display: flex;
        align-items: center;
        gap: 8px;
        padding: 7px 10px;
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        border-radius: 6px;
        font-size: 13px;
    }

    .entry-index {
        color: #64748b;
        font-weight: bold;
        font-size: 12px;
    }

    .entry-name {
        font-weight: bold;
        flex: 1;
    }

    .entry-sub {
        font-size: 12px;
        color: #475569;
        background: #e2e8f0;
        padding: 2px 6px;
        border-radius: 4px;
    }

    .divider {
        border: none;
        border-top: 1px solid #e2e8f0;
        margin: 18px 0;
    }

    .form-grid {
        display: grid;
        grid-template-columns: 1fr 1fr;
        gap: 12px;
    }

    .form-group {
        display: flex;
        flex-direction: column;
        gap: 5px;
    }

        .form-group.full-span {
            grid-column: 1 / -1;
        }

        .form-group label {
            font-size: 13px;
            font-weight: bold;
            color: #334155;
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
        background: #f1f5f9;
        border: 1px solid #cbd5e1;
        color: #334155;
        border-radius: 6px;
        padding: 2px 8px;
        font-size: 11px;
        font-weight: bold;
        cursor: pointer;
    }

    .pool-advance-grid {
        display: grid;
        grid-template-columns: repeat(auto-fill, minmax(150px, 1fr));
        gap: 8px;
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        border-radius: 8px;
        padding: 10px;
    }

    .pool-advance-item {
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 6px;
        background: #ffffff;
        border: 1px solid #cbd5e1;
        border-radius: 6px;
        padding: 6px 8px;
    }

    .pool-adv-name {
        font-size: 12px;
        font-weight: bold;
        color: #1e293b;
    }

        .pool-adv-name small {
            color: #64748b;
            font-weight: normal;
        }

    .advance-num-input {
        width: 56px;
        padding: 4px 6px;
        font-size: 13px;
        text-align: center;
    }

    .input {
        padding: 8px 10px;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        font-size: 13px;
        background: #ffffff;
    }

    .hint {
        font-size: 11px;
        color: #64748b;
    }

    .action-buttons {
        display: flex;
        flex-wrap: wrap;
        gap: 8px;
        margin-top: 16px;
    }

    .btn-primary {
        background: #2563eb;
        color: #ffffff;
        border: none;
        padding: 9px 14px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

    .btn-secondary {
        background: #e2e8f0;
        color: #1e293b;
        border: 1px solid #cbd5e1;
        padding: 9px 14px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

    .btn-success {
        background: #16a34a;
        color: #ffffff;
        border: none;
        padding: 10px 16px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 14px;
        cursor: pointer;
        width: 100%;
    }

    .btn-redraw {
        background: #0284c7;
        color: #ffffff;
        border: none;
        padding: 8px 12px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

    .btn-playoff {
        background: #7c3aed;
        color: #ffffff;
        border: none;
        padding: 8px 12px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

    .btn-outline {
        background: #eff6ff;
        color: #1d4ed8;
        border: 1px solid #93c5fd;
        padding: 8px 12px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

    .btn-danger-outline {
        background: #fef2f2;
        color: #dc2626;
        border: 1px solid #fecaca;
        padding: 8px 12px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

    .pools-grid {
        display: grid;
        grid-template-columns: repeat(auto-fill, minmax(170px, 1fr));
        gap: 10px;
        margin-bottom: 14px;
    }

    .pool-card {
        background: #f8fafc;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        padding: 10px;
    }

    .pool-title {
        display: flex;
        justify-content: space-between;
        align-items: center;
        margin-bottom: 6px;
        padding-bottom: 4px;
        border-bottom: 1px solid #e2e8f0;
        font-size: 12px;
        color: #1e3a8a;
    }

    .pool-teams {
        margin: 0;
        padding-left: 18px;
        font-size: 12px;
        line-height: 1.55;
    }

    .matches-heading {
        margin: 12px 0 8px 0;
        font-size: 14px;
    }

    .playoff-heading {
        color: #5b21b6;
        margin-top: 16px;
    }

    .matches-list {
        display: flex;
        flex-direction: column;
        gap: 6px;
        max-height: 210px;
        overflow-y: auto;
    }

    .match-item {
        display: flex;
        align-items: center;
        gap: 8px;
        padding: 7px 11px;
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        border-radius: 8px;
        font-size: 13px;
        flex-wrap: wrap;
    }

    .playoff-item {
        background: #faf5ff;
        border-color: #e9d5ff;
    }

    .match-num {
        font-size: 12px;
        color: #64748b;
        font-weight: bold;
    }

    .match-pool-tag {
        background: #dbeafe;
        color: #1d4ed8;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 11px;
        font-weight: bold;
    }

    .match-playoff-tag {
        background: #ede9fe;
        color: #5b21b6;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 11px;
        font-weight: bold;
    }

    .match-pair {
        flex: 1;
    }

    .vs {
        color: #ef4444;
        font-style: normal;
        font-weight: bold;
        margin: 0 6px;
        font-size: 12px;
    }

    .inline-diagram-block {
        margin-top: 14px;
        padding: 12px;
        background: #f8fafc;
        border: 1px solid #cbd5e1;
        border-radius: 10px;
    }

        .inline-diagram-block .matches-heading {
            margin-top: 0;
        }

    .poly-grid {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(260px, 1fr));
        gap: 10px;
    }

    .poly-card {
        background: #ffffff;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        padding: 8px;
    }

    .poly-card-top {
        display: flex;
        justify-content: space-between;
        font-size: 12px;
        color: #1e293b;
        border-bottom: 1px solid #e2e8f0;
        padding-bottom: 4px;
        margin-bottom: 4px;
    }

    .poly-svg {
        width: 100%;
        max-height: 230px;
    }

    .poly-edge {
        stroke: #1e293b;
        stroke-width: 1.7;
    }

    .poly-center-label {
        font-size: 20px;
        font-weight: 800;
        fill: #0f172a;
    }

    .poly-score-bg {
        fill: #e0f2fe;
        stroke: #0284c7;
        stroke-width: 1;
    }

    .poly-score-text {
        font-size: 10px;
        font-weight: 800;
        fill: #0369a1;
        font-family: monospace;
    }

    .poly-dot {
        fill: #2563eb;
    }

    .poly-team-text {
        font-size: 11.5px;
        font-weight: 700;
        fill: #0f172a;
    }

    .tree-scroll-wrap {
        overflow-x: auto;
        background: #ffffff;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        padding: 8px;
    }

    .coord-canvas {
        position: relative;
    }

    .coord-svg {
        position: absolute;
        left: 0;
        top: 0;
        pointer-events: none;
    }

    .bracket-line {
        stroke: #0f172a;
        stroke-width: 2;
        stroke-linejoin: round;
        stroke-linecap: round;
    }

    .coord-slot-box {
        position: absolute;
        border: 2px solid #0f172a;
        background: #ffffff;
        border-radius: 4px;
        padding: 4px 8px;
        font-size: 11px;
        display: flex;
        flex-direction: column;
        justify-content: center;
        gap: 1px;
        box-sizing: border-box;
    }

        .coord-slot-box.is-seed {
            border-color: #7c3aed;
            background: #faf5ff;
        }

    .slot-branch-pill {
        font-size: 9.5px;
        font-weight: bold;
        color: #4f46e5;
    }

    .slot-name {
        font-weight: bold;
        color: #0f172a;
        white-space: nowrap;
        overflow: hidden;
        text-overflow: ellipsis;
    }

    .coord-bye-tag {
        position: absolute;
        transform: translateY(-50%);
        background: #faf5ff;
        color: #6d28d9;
        border: 1px solid #ddd6fe;
        border-radius: 999px;
        padding: 1px 8px;
        font-size: 10px;
        font-weight: bold;
        white-space: nowrap;
    }

    .coord-match-box {
        position: absolute;
        border: 1.5px solid #334155;
        background: #f8fafc;
        border-radius: 4px;
        padding: 4px 8px;
        font-size: 10.5px;
        line-height: 1.25;
        display: flex;
        flex-direction: column;
        justify-content: center;
        gap: 1px;
        box-sizing: border-box;
    }

        .coord-match-box.has-score {
            border-color: #0284c7;
            background: #f0f9ff;
        }

        .coord-match-box.is-final-box {
            border-color: #d97706;
            background: #fffbeb;
        }

    .round-match-title {
        font-weight: bold;
        color: #0f172a;
    }

    .round-match-matchup {
        font-size: 10px;
        font-weight: 700;
        color: #1e293b;
        white-space: nowrap;
        overflow: hidden;
        text-overflow: ellipsis;
    }

    .round-match-sub {
        font-size: 9.5px;
        color: #0369a1;
        font-weight: bold;
        white-space: nowrap;
        overflow: hidden;
        text-overflow: ellipsis;
    }

    .coord-crown-box {
        position: absolute;
        display: flex;
        flex-direction: column;
        align-items: center;
        justify-content: center;
        background: #fffbeb;
        border: 1.5px solid #f59e0b;
        border-radius: 8px;
        box-sizing: border-box;
        padding: 4px;
    }

    .crown-symbol {
        font-size: 24px;
        line-height: 1;
    }

    .crown-label {
        font-size: 11px;
        font-weight: 800;
        color: #b45309;
        margin-top: 2px;
        max-width: 100%;
        white-space: nowrap;
        overflow: hidden;
        text-overflow: ellipsis;
    }

    @media (max-width: 900px) {
        .draw-grid,
        .form-grid {
            grid-template-columns: 1fr;
        }
    }
</style>