package rule

// Happy emits a global default with no conditions and account defaults
// with a sole user condition. Never infer them from a rule's debug text.
func (r *DefaultRule) HappyFallback() bool {
	if r.invert || len(r.allItems) > 1 {
		return false
	}
	if len(r.allItems) == 0 {
		return true
	}
	_, account := r.allItems[0].(*UserItem)
	return account
}
